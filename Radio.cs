using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Il2Cpp;
using LiteNetLib.Utils;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

namespace LanDuo;

internal static class Radio
{
    internal static bool Enabled;
    internal static bool MenuOpen=>options;
    static Func<IEnumerable> states;
    static Func<bool> chat, loading, dialog;
    static Func<string> localScene;
    static Func<int,string> playerName;
    static FieldInfo sx,sy,sz,scene,health,pose,activity,session;
    static readonly KeyCode[] keys={KeyCode.LeftAlt,KeyCode.Mouse3,KeyCode.Mouse4,KeyCode.RightControl,KeyCode.CapsLock,KeyCode.None};
    static readonly string[] captions={"Левый Alt","Мышь 4","Мышь 5","Правый Ctrl","Caps Lock","Выкл."};
    static KeyCode key=KeyCode.LeftAlt;
    static bool toggle,capturing;
    const int DefaultVolume=500, MaxVolume=1000;
    static int volume=DefaultVolume,selection,peer=-1,room,errors,previousAlert;
    static bool muted,hud=true,stereo=true,marks=true,options,online,same,compatible,talking,guiFailed,dirty,armed;
    static float now,scanAt,helloAt,heardUntil,toastUntil,saveAt,range,pan,markerUntil,secondAt,lastMark=-10,lastIncoming=-10;
    static string player,alert,way,toast,area;
    static object currentSession;
    static Vector3 local,remote,marker,queued;
    static bool distress;
    static AudioPump audio;
    static uint serial;
    static GUIStyle text,small,strong,center;
    static Color Ice, Warm, Danger, Paper, Bg;
    static string Settings => Path.Combine(MelonEnvironment.UserDataDirectory,"LanDuo-Preferences.txt");

    internal static void Install(Assembly mod)
    {
        if(!Link.Installed) throw new InvalidOperationException("Duo network missing");
        var n=mod.Network("CoopNetwork");
        states=n.Method("FreshRemoteStates").CreateDelegate<Func<IEnumerable>>();
        session=n.Field("s_Session");
        playerName=n.Method("PlayerName").CreateDelegate<Func<int,string>>();
        localScene=mod.Network("LocalPlayer").Method("CurrentScene").CreateDelegate<Func<string>>();
        loading=mod.Network("LocalPlayer").Method("SceneLoading").CreateDelegate<Func<bool>>();
        chat=mod.GetType("TLDMultiplayer.Features.Chat.ChatWindow",true).Method("get_KeysTaken").CreateDelegate<Func<bool>>();
        dialog=mod.Network("MultiplayerMenu").Method("get_DialogOpen").CreateDelegate<Func<bool>>();
        var p=mod.Network("PlayerState");
        sx=p.Field("X"); sy=p.Field("Y"); sz=p.Field("Z"); scene=p.Field("Scene");
        health=p.Field("Health"); pose=p.Field("Pose"); activity=p.Field("Activity");
        Enabled=true;
    }
    internal static void LoadPreferences()
    {
        try {
            if(!string.IsNullOrEmpty(MelonEnvironment.UserDataDirectory) && File.Exists(Settings)) {
                foreach(var line in File.ReadLines(Settings).Take(12)) {
                    var v=line.Split('=');
                    if(v.Length!=2 || !int.TryParse(v[1],out int value)) continue;
                    switch(v[0]) {
                        case "key": key=keys[Math.Clamp(value,0,keys.Length-1)];break;
                        case "mic": if(value==0 || Bindable((KeyCode)value)) key=(KeyCode)value;break;
                        case "toggle": toggle=value==1;break;
                        case "volume": volume=LegacyVolume(value);break;
                        case "voiceLevel": volume=Math.Clamp(value,10,MaxVolume);break;
                        case "mute": muted=value==1;break;
                        case "hud": hud=value==1;break;
                        case "stereo": stereo=value==1;break;
                        case "marks": marks=value==1;break;
                        case "pickup": QuickPickup.Prefetch=value==1;break;
                    }
                }
            }
        } catch(Exception e) { MelonLogger.Warning("Duo preferences: "+e.Message); }
    }
    internal static int LegacyVolume(int value) => value is 100 or 200 ? DefaultVolume : Math.Clamp(value,10,200);
    static void Save()
    {
        if(!dirty) return;
        dirty=false;
        try {
            File.WriteAllLines(Settings,new[]{"mic="+(int)key,"toggle="+(toggle?1:0),"voiceLevel="+volume,"mute="+(muted?1:0),
                "hud="+(hud?1:0),"stereo="+(stereo?1:0),"marks="+(marks?1:0),"pickup="+(QuickPickup.Prefetch?1:0)});
        } catch(Exception e) { MelonLogger.Warning("Duo preferences: "+e.Message); }
    }
    internal static void Shutdown()
    {
        Enabled=false; audio?.Dispose(); audio=null; Save();
    }
    static void Forget()
    {
        audio?.Reset(); compatible=same=armed=talking=options=capturing=false; peer=-1;
        player=way=alert=area=null; previousAlert=0;
        scanAt=helloAt=markerUntil=secondAt=heardUntil=toastUntil=0;
        lastMark=lastIncoming=-10;
    }
    static void Note(string s,float seconds=3) { toast=s; toastUntil=now+seconds; }
    internal static string Condition(int flags,int poseBits,int act)
    {
        if(act==13) return "Погиб";
        if((poseBits&64)!=0 || act==11) return "Без сознания";
        if((flags&6)==6) return "Критическое состояние • кровь";
        if((flags&4)!=0) return "Кровотечение";
        if((flags&2)!=0) return "Критическое состояние";
        if((flags&8)!=0) return "Растяжение";
        if((flags&1)!=0) return "Ранен";
        return "";
    }
    internal static string Direction(float forward,float right)
    {
        if(Math.Abs(right)+Math.Abs(forward)<.5f) return "рядом";
        int sector=((int)MathF.Round(MathF.Atan2(right,forward)*4/MathF.PI)+8)%8;
        return sector switch {0=>"впереди",1=>"впереди справа",2=>"справа",3=>"сзади справа",
            4=>"сзади",5=>"сзади слева",6=>"слева",_=>"впереди слева"};
    }
    internal static bool ValidMark(byte kind,int packetRoom,int currentRoom,float dx,float dy,float dz) =>
        kind<=1 && packetRoom==currentRoom && dx*dx+dy*dy+dz*dz<=150f*150f;
    static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    static void Scan()
    {
        scanAt=now+.05f;
        string a=localScene();
        var t=GameManager.GetPlayerTransform();
        if (t==null || string.IsNullOrEmpty(a)) { if(peer>=0) Forget(); return; }
        object state=null; int other=-1;
        foreach(ITuple pair in states()) { other=(int)pair[0]; state=pair[1]; break; }
        if(state==null || other<0) { if(peer>=0) Forget(); return; }
        if(other!=peer || a!=area) {
            Forget(); peer=other; area=a; room=Speech.SceneId(a);
            string raw=playerName(peer)??"Напарник";
            player=new string(raw.Where(c=>!char.IsControl(c)).Take(22).ToArray());
            Note("Home  •  Связь и настройки",5);
        }
        local=t.position;
        remote=new Vector3((float)sx.GetValue(state),(float)sy.GetValue(state),(float)sz.GetValue(state));
        bool together=a==(string)scene.GetValue(state) && Finite(remote) && Finite(local);
        if(together!=same) { audio?.Reset(); armed=false; heardUntil=markerUntil=secondAt=0; }
        same=together;
        if(!same) { alert=""; previousAlert=0; return; }
        var camera=GameManager.GetVpFPSCamera();
        var head=camera!=null?camera.transform:t;
        var offset=remote-local;
        range=offset.magnitude;
        float side=Vector3.Dot(offset,head.right);
        way=Direction(Vector3.Dot(offset,head.forward),side);
        pan=Math.Clamp(side/Math.Max(.75f,range),-1,1);
        int hp=Convert.ToInt32(health.GetValue(state)), p=Convert.ToInt32(pose.GetValue(state)), act=Convert.ToInt32(activity.GetValue(state));
        alert=Condition(hp,p,act);
        int urgent=(hp&6)|(p&64);
        if(hud && (urgent & ~previousAlert)!=0 && alert.Length>0) Note(player+"  •  "+alert,5);
        previousAlert=urgent;
    }
    static void Hello(bool answer) => Link.Send(peer,Link.Hello,w=>{w.Put((byte)1);w.Put((byte)(answer?1:0));});
    internal static void Receive(int id,byte type,NetDataReader r)
    {
        if(!online || id!=peer || peer<0 || currentSession!=session.GetValue(null)) return;
        if(type==Link.Hello) {
            if(r.AvailableBytes!=2 || r.GetByte()!=1) return;
            byte reply=r.GetByte();
            if(reply>1) return;
            compatible=true;
            if(reply==0) Hello(true);
            return;
        }
        if(!compatible || !same || loading()) return;
        if(type==Link.Voice) {
            if(muted || audio==null || Speech.Gain(range)<=0) return;
            var f=Speech.Read(r,room);
            if(f!=null && audio.Play(f) && Speech.Peak(f.Data)>.006f) heardUntil=now+.28f;
        } else if(type==Link.Marker && marks && now-lastIncoming>=.45f && r.AvailableBytes==17) {
            byte op=r.GetByte();
            int fromRoom=r.GetInt();
            var at=new Vector3(r.GetFloat(),r.GetFloat(),r.GetFloat());
            if(!ValidMark(op,fromRoom,room,at.x-remote.x,at.y-remote.y,at.z-remote.z)) return;
            lastIncoming=now; marker=at; distress=op==1;
            markerUntil=now+(distress?20:12);
            Note(player+(distress?"  •  Нужна помощь!":"  •  Сюда"),3);
        }
    }
    static void Mark(bool urgent)
    {
        lastMark=now; secondAt=0;
        var at=urgent?local:queued;
        Link.Send(peer,Link.Marker,w=>{ w.Put((byte)(urgent?1:0)); w.Put(room); w.Put(at.x); w.Put(at.y); w.Put(at.z); });
        Note(urgent?"Запрос помощи отправлен":"Метка отправлена",1.6f);
    }
    static void MarkKeys()
    {
        if(!marks || !same || !compatible || options || InterfaceManager.IsOverlayActiveImmediate()) { secondAt=0; return; }
        if(Input.GetKeyDown(KeyCode.Mouse2) && now-lastMark>.65f) {
            if(secondAt>0 && now<=secondAt) { Mark(true); return; }
            var cam=GameManager.GetVpFPSCamera();
            if(cam==null) return;
            var tr=cam.transform;
            var origin=tr.position;
            queued=Physics.Raycast(origin,tr.forward,out var hit,120f,-5,QueryTriggerInteraction.Ignore) ? hit.point : local;
            secondAt=now+.31f;
        }
        if(secondAt>0 && now>secondAt) Mark(false);
    }
    internal static bool Bindable(KeyCode k) =>
        (int)k>=8 && (int)k<=329 && Enum.IsDefined(typeof(KeyCode),k) &&
        k is not (KeyCode.Escape or KeyCode.Tab or KeyCode.Return or KeyCode.KeypadEnter or
            KeyCode.Home or KeyCode.End or KeyCode.Insert or KeyCode.F6 or KeyCode.F7 or KeyCode.F8 or KeyCode.F9 or
            KeyCode.Mouse0 or KeyCode.Mouse1 or KeyCode.Mouse2 or KeyCode.Backspace or
            KeyCode.V or KeyCode.K or KeyCode.LeftArrow or KeyCode.RightArrow or KeyCode.UpArrow or KeyCode.DownArrow);
    static string KeyName() {
        int i=Array.IndexOf(keys,key);
        return i>=0?captions[i]:key.ToString();
    }
    internal static bool NextMic(bool latch,bool previous,bool down,bool held,bool allowed) =>
        allowed && (latch ? (down ? !previous : previous) : held && (previous || down));
    static void Changed() { dirty=true; saveAt=now+.6f; }
    static void Keys()
    {
        if(Input.GetKeyDown(KeyCode.Home)) { options=!options; capturing=armed=false; return; }
        if(capturing) {
            if(Input.GetKeyDown(KeyCode.Escape)) { capturing=false; return; }
            if(!Input.anyKeyDown) return;
            if(Input.GetKeyDown(KeyCode.Backspace)) key=KeyCode.None;
            else {
                var k=Enum.GetValues<KeyCode>().FirstOrDefault(k=>Bindable(k) && Input.GetKeyDown(k));
                if(k==KeyCode.None) { Note("Клавиша занята. Выберите другую.",2); return; }
                key=k;
            }
            capturing=false; Changed(); return;
        }
        if(Input.GetKeyDown(KeyCode.Insert)) { hud=!hud; Changed(); }
        if(Input.GetKeyDown(KeyCode.End)) {
            muted=!muted; Changed();
            Note(muted?"Голос напарника выключен":"Голос напарника включён");
        }
        if(!options) return;
        if(Input.GetKeyDown(KeyCode.UpArrow)) selection=(selection+7)%8;
        if(Input.GetKeyDown(KeyCode.DownArrow)) selection=(selection+1)%8;
        int d=Input.GetKeyDown(KeyCode.LeftArrow)?-1:Input.GetKeyDown(KeyCode.RightArrow)?1:0;
        if(d==0) return;
        switch(selection) {
            case 0: if(d>0) { capturing=true; return; } key=KeyCode.LeftAlt; break;
            case 1: toggle=!toggle; break;
            case 2: volume=Math.Clamp(volume+((volume>200 || volume==200 && d>0)?50:10)*d,10,MaxVolume); break;
            case 3: muted=!muted; break;
            case 4: stereo=!stereo; break;
            case 5: hud=!hud; break;
            case 6: marks=!marks; markerUntil=0; break;
            case 7: QuickPickup.Prefetch=!QuickPickup.Prefetch; break;
        }
        Changed();
    }
    internal static bool Audible(bool sessionOk,bool negotiated,bool shared,float distance) =>
        sessionOk && negotiated && shared && Speech.Gain(distance)>0;

    internal static void Tick()
    {
        try {
            now=Time.unscaledTime;
            if(dirty && now>=saveAt) Save();
            if(!Link.Connected() || loading()) {
                if(online) { Forget(); online=false; currentSession=null; audio?.Dispose(); audio=null; }
                return;
            }
            var active=session.GetValue(null);
            if(!online || active!=currentSession) { Forget(); currentSession=active; online=true; }
            if(now>=scanAt) Scan();
            if(peer<0) return;
            if(!compatible && now>=helloAt) { helloAt=now+2; Hello(false); }
            bool control=Application.isFocused && !chat() && !dialog() && !uConsole.IsOn();
            if(control) { Keys(); MarkKeys(); }
            else { secondAt=0; armed=capturing=false; }
            bool audible=Audible(online,compatible,same,range);
            bool allowed=control && !options && !guiFailed && key!=KeyCode.None && !Input.GetKey(KeyCode.Tab);
            bool down=allowed && Input.GetKeyDown(key);
            armed=NextMic(toggle,armed,down,allowed && Input.GetKey(key),allowed && audible);
            if(down && !audible) Note(!compatible?"Обновите LAN Duo на обоих ПК":!same?"Напарник в другой локации":"Напарник дальше 40 м",2);
            talking=armed;
            if(audible) audio??=new AudioPump();
            if(audio==null) return;
            audio.Update(talking,(audible && !muted)?Speech.Gain(range):0,stereo?pan:0,volume*.01f);
            if(audio.Error!=null) { Note(audio.Error,5); audio.Error=null; }
            if(talking) {
                for(int i=0;i<5;i++) {
                    var f=audio.Next(); if(f==null) break;
                    f.Room=room; f.Sequence=++serial;
                    Link.Audio(f.Write);
                }
            }
        } catch(Exception e) {
            audio?.Reset(); talking=armed=false;
            if(++errors<=3) MelonLogger.Warning("Duo voice tick: "+e);
            if(errors>=5) Shutdown();
        }
    }

    static GUIStyle Style(int size,TextAnchor alignment)
    {
        var s=new GUIStyle(GUI.skin.label);
        s.fontSize=size; s.alignment=alignment; s.richText=false; s.wordWrap=false;
        s.normal.textColor=Color.white;
        return s;
    }
    static void Box(float x,float y,float w,float h,Color c)
    {
        GUI.color=c;
        GUI.DrawTexture(new Rect(x,y,w,h),Texture2D.whiteTexture);
    }
    static void Label(float x,float y,float w,string s,GUIStyle style,Color c)
    {
        GUI.color=c; GUI.Label(new Rect(x,y,w,25),s,style);
    }
    static string Toggle(bool x) => x?"Вкл.":"Выкл.";
    static void Menu(float x,float y)
    {
        Box(x,y,430,417,Bg);
        Box(x,y,430,3,Ice);
        Label(x+16,y+12,395,"LAN DUO   1.7.0     /     F9 — ждать",strong,Ice);
        string[] labels={"Клавиша микрофона","Режим микрофона","Громкость напарника","Заглушить напарника","Стереопозиция","Панель напарника","Метки колёсиком","Быстрое поднятие"};
        string[] values={capturing?"Нажмите кнопку":KeyName(),toggle?"Вкл. / выкл.":"Удержание",volume+"%",Toggle(muted),Toggle(stereo),Toggle(hud),Toggle(marks),Toggle(QuickPickup.Prefetch)};
        for(int i=0;i<labels.Length;i++) {
            float row=y+49+i*30;
            if(i==selection) Box(x+9,row-1,412,28,new Color(.18f,.33f,.38f,.9f));
            Label(x+16,row,213,labels[i],text,Paper);
            Label(x+230,row,190,(i==selection?"<  ":"")+values[i]+(i==selection?"  >":""),text,i==selection?Warm:Ice);
        }
        Label(x+16,y+294,400,capturing?"Esc — отмена    •    Backspace — убрать клавишу":
            selection==0?"Вправо — назначить    •    Влево — вернуть левый Alt":
            selection==1?"Вкл. / выкл. — нажмите для начала и конца разговора":"Стрелки — выбор и настройка",small,Ice);
        Label(x+16,y+321,400,"Home — закрыть    •    Insert — панель    •    End — звук",small,Paper);
        Label(x+16,y+348,400,"F6 — обмен    •    F7 — отмена    •    F8 — синхронизация",small,Paper);
        Label(x+16,y+378,400,"Напарник  •  "+Recovery.Status(true,same),small,Warm);
    }
    static void Beacon()
    {
        if(!same || !marks || markerUntil<=now) return;
        var cam=Camera.main;
        if(cam==null) return;
        Vector3 at=distress?remote:marker;
        Vector3 pos=cam.WorldToScreenPoint(at+Vector3.up*(distress?1.95f:.28f));
        if(!Finite(pos)) return;
        float x=pos.x,y=Screen.height-pos.y;
        if(pos.z<=0) { x=x<Screen.width/2?Screen.width:0; y=Screen.height*.64f; }
        x=Math.Clamp(x,94,Math.Max(94,Screen.width-94));
        y=Math.Clamp(y,72,Math.Max(72,Screen.height-78));
        var color=distress?Danger:Warm;
        Box(x-85,y-32,170,29,Bg);
        Label(x-85,y-30,170,(distress?"Помощь":"Сюда")+"  •  "+(int)(at-local).magnitude+" м",center,color);
        Box(x-4,y,8,8,color);
    }
    internal static void Draw()
    {
        if(!online || peer<0 || guiFailed) return;
        var old=GUI.color;
        try {
            if(text==null) {
                Ice=new(.58f,.86f,.91f); Warm=new(1,.76f,.41f); Danger=new(1,.49f,.39f);
                Paper=new(.94f,.95f,.94f); Bg=new(.035f,.058f,.075f,.87f);
                text=Style(16,TextAnchor.MiddleLeft); small=Style(13,TextAnchor.MiddleLeft);
                strong=Style(18,TextAnchor.MiddleLeft); center=Style(16,TextAnchor.MiddleCenter);
            }
            float x=22,y=Math.Min(Math.Max(86,Screen.height*.13f),Math.Max(0,Screen.height-420));
            float top=y;
            bool heard=now<heardUntil && !muted && same && range<40;
            if(options) Menu(x,y);
            else if(hud) {
                bool warning=hud && same && !string.IsNullOrEmpty(alert);
                string activity=Recovery.Status(false,same);
                float h=(warning?117:91)+(activity.Length==0?0:25);
                top=y+h+6;
                Box(x,y,285,h,Bg);
                Box(x,y,3,h,warning?Danger:heard?Warm:Ice);
                Label(x+13,y+5,199,player,strong,Paper);
                Label(x+222,y+6,63,"Home",small,Ice);
                string location=same?$"{range:F0} м   •   {way}":"Другая локация";
                Label(x+13,y+32,265,location,text,Ice);
                string status=!compatible?"Ожидание LAN Duo":muted?"Голос выключен  •  End":heard?"Говорит напарник":
                    (!same || range>=40)?"Вне слышимости":key==KeyCode.None?"Микрофон выключен":KeyName()+(toggle?"  •  вкл. / выкл.":"  •  удерживать");
                Label(x+13,y+58,265,status,small,heard?Warm:Paper);
                if(warning) Label(x+13,y+84,267,alert,text,Danger);
                if(activity.Length!=0) Label(x+13,y+(warning?110:84),265,activity,small,Warm);
            }
            if(talking) {
                Box(x,top,285,39,Bg);
                Box(x+15,top+8,7,13,Ice);
                Box(x+11,top+16,2,7,Ice); Box(x+24,top+16,2,7,Ice);
                Box(x+12,top+23,13,2,Ice); Box(x+17,top+25,3,4,Ice); Box(x+14,top+29,9,2,Ice);
                Label(x+32,top+6,132,audio?.Open==true?"Микрофон включён":"Микрофон…",small,Ice);
                float meter=MathF.Sqrt(audio?.Meter??0);
                for(int i=0;i<12;i++) Box(x+165+i*9,top+13,6,13,meter*12>i?Ice:new Color(.25f,.33f,.38f));
            }
            if(toastUntil>now) {
                float left=Screen.width/2-225;
                Box(left,Screen.height*.76f,450,34,Bg);
                Label(left,Screen.height*.76f+4,450,toast,center,Warm);
            }
            if(!options) Beacon();
        } catch(Exception e) { guiFailed=true; audio?.Reset(); MelonLogger.Warning("Duo HUD: "+e); }
        finally { GUI.color=old; }
    }
}
