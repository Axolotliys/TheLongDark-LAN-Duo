using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;
using Il2Cpp;
using LiteNetLib.Utils;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

internal enum Step : byte { Offer=1, Accept, Commit, Cancel, Prepare, Prepared, Delivered }
internal sealed class Basket {
    internal int from,to;
    internal readonly List<(string prefab,string data)> goods=new();
    internal void Write(NetDataWriter w) {
        w.Put((byte)1); w.Put(from); w.Put(to); w.Put((byte)goods.Count);
        foreach(var (name,data) in goods) { w.Put(name,128); w.Put(data,50000); }
    }
    internal static Basket Read(NetDataReader r,int sender,int target,int count) {
        try {
            if(count is <1 or >6 || sender<=0 || target<=0 || r.AvailableBytes is <10 or >60000 ||
               r.GetByte()!=1 || r.GetInt()!=sender || r.GetInt()!=target || r.GetByte()!=count) return null;
            var b=new Basket{from=sender,to=target};
            for(int i=0;i<count;i++) {
                string p=r.GetString(128),d=r.GetString(50000);
                if(!p.StartsWith("GEAR_",StringComparison.OrdinalIgnoreCase) ||
                   p.Any(c=>!(char.IsLetterOrDigit(c) || c=='_' || c=='-' || c==' ')) ||
                   string.IsNullOrWhiteSpace(d) || d.Length>50000) return null;
                b.goods.Add((p,d));
            }
            return r.AvailableBytes==0?b:null;
        } catch { return null; }
    }
}
internal sealed class TradeFrame
{
    internal readonly Step Kind;
    internal readonly int Mine, Theirs;
    internal readonly string Text;
    internal TradeFrame(Step kind,int mine,int theirs,string text="")
    {
        Kind=kind; Mine=mine; Theirs=theirs; Text=text;
    }
    internal void Write(NetDataWriter w)
    {
        w.Put((byte)3); w.Put((byte)Kind); w.Put(Mine); w.Put(Theirs); w.Put(Text,480);
    }
    internal static TradeFrame Read(NetDataReader r)
    {
        if (r.AvailableBytes<12 || r.AvailableBytes>2048 || r.GetByte()!=3) return null;
        var op=(Step)r.GetByte();
        int a=r.GetInt(), b=r.GetInt();
        string s=r.GetString(480);
        if (r.AvailableBytes!=0 || op<Step.Offer || op>Step.Delivered || a<0 || b<0 || (a==0 && b==0)) return null;
        if (op==Step.Offer) {
            if (a==0 || string.IsNullOrWhiteSpace(s) || s.Length>480 || s.Split('\n').Length>6 ||
                s.Any(c=>c=='<' || c=='>' || (char.IsControl(c) && c!='\n'))) return null;
        } else if (s!="" || (op!=Step.Cancel && (a==0 || b==0))) return null;
        return new TradeFrame(op,a,b,s);
    }
}

// Offer IDs bind both confirmations to the same two immutable lists.
// The host orders the final decision. Only local input can approve a transfer.
internal sealed class Deal
{
    internal int Mine, Theirs;
    internal string Outgoing, Incoming;
    internal bool Accepted, PartnerAccepted, Committed, Preparing, Ready, Deposited, Receipt;
    internal bool Both => Mine!=0 && Theirs!=0;
    internal bool CanPrepare => Both && Accepted && PartnerAccepted && !Committed && !Preparing;
    internal bool CanCommit => Both && Accepted && PartnerAccepted && Preparing && Ready && !Committed;
    internal bool Prepare() {
        if(!CanPrepare) return false;
        Preparing=true; return true;
    }
    internal TradeFrame Frame(Step s) => new(s,Mine,Theirs,s==Step.Offer ? Outgoing : "");
    internal void Stage(int id,string text)
    {
        if (Mine!=0 || id<=0) throw new InvalidOperationException();
        Mine=id; Outgoing=text;
    }
    internal bool Accept()
    {
        if (!Both || Accepted || Committed) return false;
        Accepted=true;
        return true;
    }
    internal bool Match(TradeFrame f) => Both && f.Mine==Theirs && f.Theirs==Mine;
    internal bool Receive(TradeFrame f,bool host)
    {
        if (f==null) return false;
        if (Committed) {
            if(f.Kind!=Step.Delivered || !Deposited || Receipt || !Match(f)) return false;
            Receipt=true; return true;
        }
        if (f.Kind==Step.Offer) {
            if (Theirs!=0 || (f.Theirs!=0 && f.Theirs!=Mine)) return false;
            Theirs=f.Mine; Incoming=f.Text;
            return true;
        }
        if (f.Kind==Step.Cancel) {
            if (Theirs==0) return Mine!=0 && f.Theirs==Mine;
            return (f.Mine==0 || f.Mine==Theirs) && (f.Theirs==0 || f.Theirs==Mine);
        }
        if (!Match(f)) return false;
        if (f.Kind==Step.Accept && host && !PartnerAccepted) { PartnerAccepted=true; return true; }
        if (f.Kind==Step.Prepare && !host && Accepted && !Preparing) { Preparing=true; return true; }
        if (f.Kind==Step.Prepared && host && Preparing && !Ready) { Ready=true; return true; }
        if (f.Kind==Step.Commit && !host && Accepted && Preparing) { Committed=true; return true; }
        return false;
    }
}

internal static class Exchange
{
    internal static bool Enabled;
    internal static bool Busy=>deal!=null || dispatching;
    static FieldInfo open, asking, target;
    static Func<List<GearItem>> staged;
    static Func<GearItem,string> describe;
    static Func<int,bool> near;
    static Func<int> aimed;
    static Func<bool> chat, wheel, dialog;
    static MethodInfo blocked;
    static FieldInfo box;
    static Func<string,string> prefab;
    static Func<string,string,GearItem> create;
    static Action<GearItem> destroy;
    static Basket incoming;
    static Action<int> show;
    static Action close;
    static Action<string> returnAll;
    static int peer=-1;
    static Deal deal;
    static (IntPtr id,int units)[] offered;
    static bool picking, cancelPick, dispatching, guiFailed;
    static float deadline, allowAt;
    static GUIStyle title, line, action;
    static bool Held => deal!=null && deal.Mine!=0;
    static bool Locked => Held && (deal.Committed || (deal.Accepted && !Link.Host()));
    static bool IsOpen => (bool)open.GetValue(null);
    static bool IsAsking => (bool)asking.GetValue(null);
    static bool Valid(int id) => Link.Connected() && id>=0 && Link.SameScene(id) && near(id);

    internal static void Install(Assembly mod)
    {
        if (!Link.Installed) throw new InvalidOperationException("Duo channel missing");
        var give=mod.GetType("TLDMultiplayer.Features.CoopRadial.GiveWindow",true);
        var radial=mod.GetType("TLDMultiplayer.Features.CoopRadial.CoopWheel",true);
        var chatWindow=mod.GetType("TLDMultiplayer.Features.Chat.ChatWindow",true);
        open=give.Field("s_Open"); asking=give.Field("s_Asking"); target=give.Field("s_Target");
        staged=give.Method("Staged").CreateDelegate<Func<List<GearItem>>>();
        describe=give.Method("Describe").CreateDelegate<Func<GearItem,string>>();
        near=give.Method("Near").CreateDelegate<Func<int,bool>>();
        aimed=radial.Method("AimedPartner").CreateDelegate<Func<int>>();
        chat=chatWindow.Method("get_KeysTaken").CreateDelegate<Func<bool>>();
        wheel=radial.Method("get_KeysTaken").CreateDelegate<Func<bool>>();
        dialog=mod.Network("MultiplayerMenu").Method("get_DialogOpen").CreateDelegate<Func<bool>>();
        blocked=radial.Method("WhyNotOpen");
        box=give.Field("s_Box");
        var sync=mod.Network("World.WorldSync");
        prefab=sync.Method("GearPrefab").CreateDelegate<Func<string,string>>();
        create=sync.Method("CreateGear").CreateDelegate<Func<string,string,GearItem>>();
        destroy=sync.Method("DestroyGear").CreateDelegate<Action<GearItem>>();
        show=give.Method("Open").CreateDelegate<Action<int>>();
        close=give.Method("Close").CreateDelegate<Action>();
        returnAll=give.Method("ReturnAll").CreateDelegate<Action<string>>();
        var h=new HarmonyLib.Harmony("lan.duo.exchange");
        void Before(string m,string method) => h.Patch(give.Method(m),prefix:new HarmonyMethod(typeof(Exchange).Method(method)));
        try {
            Before("Apply",nameof(OfferInstead));
            Before("Ask",nameof(BackInstead));
            Before("Update",nameof(NativeUpdate));
            Before("Reset",nameof(NativeReset));
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }

    static void Notice(string message) => Link.Announce("LAN Duo: "+message,"LAN Duo: "+message);
    static void Send(Step op) => Link.Send(peer,Link.Trade,deal.Frame(op).Write);
    static void Clear()
    {
        deal=null; incoming=null; offered=null; peer=-1; picking=cancelPick=false;
    }
    static void NativeReset() => Clear(); // original Reset returns all staged gear
    static bool NativeUpdate() => !Held;
    static bool BackInstead()
    {
        if (!picking) return true;
        Cancel("Обмен отменён");
        return false;
    }
    static (IntPtr id,int units)[] Identity(List<GearItem> items) =>
        items.Select(g=>(g.Pointer,g.m_StackableItem==null?1:g.m_StackableItem.m_Units)).ToArray();
    internal static bool SameItems((IntPtr id,int units)[] before,(IntPtr id,int units)[] after) =>
        before!=null && after!=null && before.Length is >=1 and <=6 && before.SequenceEqual(after) &&
        before.All(x=>x.id!=IntPtr.Zero && x.units>0) && before.Select(x=>x.id).Distinct().Count()==before.Length;
    static string Preview(List<GearItem> list)
    {
        if (list.Count is <1 or >6) return null;
        return string.Join("\n",list.Select(g=>{
            string name=new string(describe(g).Where(c=>!char.IsControl(c) && c!='<' && c!='>').Take(54).ToArray());
            return name+"  ·  "+Math.Clamp((int)MathF.Round(g.GetNormalizedCondition()*100),0,100)+"%";
        }));
    }
    static bool OfferInstead()
    {
        if (dispatching) return false;
        if (Held) return false;
        if (!picking) return true; // V -> Give uses the unmodified 13bit flow
        try {
            if (cancelPick || !Valid(peer) || (int)target.GetValue(null)!=peer) {
                Cancel("Обмен отменён");
                return false;
            }
            var items=staged();
            string text=Preview(items);
            if (text==null) { Cancel("Выберите от 1 до 6 позиций"); return false; }
            offered=Identity(items);
            if(!SameItems(offered,offered)) { Cancel("Проверьте количество и состав вещей"); return false; }
            deal.Stage(RandomNumberGenerator.GetInt32(1,int.MaxValue),text);
            picking=false;
            // Keep originals in the stock temporary box until a matching receipt.
            asking.SetValue(null,true);
            deadline=Time.unscaledTime+60;
            allowAt=Time.unscaledTime+.5f;
            Send(Step.Offer);
        } catch(Exception e) { Fail(e); }
        return false;
    }
    static void Cancel(string reason,bool notify=true)
    {
        if (deal==null) return;
        if(deal.Committed) reason="Нет подтверждения передачи. Сверьте оба инвентаря";
        if (notify && (deal.Mine!=0 || deal.Theirs!=0) && Link.Active()) {
            try { Send(Step.Cancel); } catch(Exception e) { MelonLogger.Warning(e.Message); }
        }
        if (picking && IsOpen) {
            cancelPick=true;
            close();
            return;
        }
        if (Held) asking.SetValue(null,false);
        bool ours=picking || Held;
        Clear();
        if (ours) returnAll(reason);
        Notice(reason);
    }
    static void Fail(Exception ex)
    {
        MelonLogger.Warning("Duo trade: "+ex);
        if (deal!=null) Cancel("Ошибка обмена");
    }
    static bool Pack() {
        var b=new Basket{from=deal.Mine,to=deal.Theirs};
        foreach(var gear in staged()) {
            string name=prefab(gear.gameObject.name), data=gear.SerializeToString();
            if(name==null || name.Length>128 || string.IsNullOrEmpty(data) || System.Text.Encoding.UTF8.GetByteCount(data)>50000) return false;
            b.goods.Add((name,data));
        }
        var test=new NetDataWriter(); b.Write(test);
        var check=Basket.Read(new NetDataReader(test),b.from,b.to,offered.Length);
        if(check==null || !check.goods.SequenceEqual(b.goods)) return false;
        Link.Send(peer,Link.Basket,b.Write);
        return true;
    }
    internal static void Parcel(int id,NetDataReader r) {
        if(id!=peer || !Held || !deal.Accepted || !deal.Preparing || deal.Committed || incoming!=null ||
           !Valid(id) || !Recovery.Fresh(id)) return;
        incoming=Basket.Read(r,deal.Theirs,deal.Mine,deal.Incoming.Split('\n').Length);
        if(incoming==null) { Cancel("Ошибка проверки вещей"); return; }
        if(!Link.Host()) {
            if(!Intact() || Time.unscaledTime>=deadline) { Cancel("Обмен отменён до передачи"); return; }
            Send(Step.Prepared);
        }
    }
    static void Finish()
    {
        if(!Held || !deal.Committed || deal.Deposited || incoming==null) return;
        var pending=new List<GearItem>();
        dispatching=true;
        try {
            var manager=GameManager.GetPlayerManagerComponent();
            if(manager==null) throw new InvalidOperationException("No backpack");
            foreach(var (name,data) in incoming.goods) {
                var gear=create(name,data);
                if(gear==null) throw new InvalidOperationException("Cannot decode trade item");
                pending.Add(gear);
            }
            for(int i=0;i<pending.Count;i++) {
                var g=pending[i];
                var result=manager.AddItemToPlayerInventory(g,false,true);
                if(result==null) throw new InvalidOperationException("Backpack rejected item");
                pending[i]=null;
                if(result.Pointer!=g.Pointer) GearManager.DestroyGearObject(g);
            }
            deal.Deposited=true;
            deadline=Time.unscaledTime+30;
            Send(Step.Delivered);
        } finally {
            dispatching=false;
            foreach(var g in pending) if(g!=null && !g.m_InPlayerInventory) destroy(g);
        }
    }
    static void ReleaseOriginals() {
        if(!Held || !deal.Receipt || !deal.Deposited) return;
        var items=staged();
        var container=(Container)box.GetValue(null);
        if(!IsAsking || container==null || !SameItems(offered,Identity(items))) { Cancel("Проверьте вещи",false); return; }
        foreach(var gear in items) container.DestroyGear(gear);
        asking.SetValue(null,false); Clear();
        Notice("Обмен завершён • обе передачи подтверждены");
    }
    static void Decide()
    {
        if (deal==null || !Link.Host() || (!deal.CanPrepare && !deal.CanCommit)) return;
        if (!Valid(peer) || !Recovery.Fresh(peer) || !Intact() || Time.unscaledTime>=deadline) { Cancel("Обмен отменён"); return; }
        if(deal.Prepare()) {
            deadline=Time.unscaledTime+12;
            Send(Step.Prepare);
            if(!Pack()) Cancel("Не удалось упаковать вещи. Уменьшите предложение");
            return;
        }
        if(incoming==null) { Cancel("Не получены вещи напарника"); return; }
        Send(Step.Commit);
        deal.Committed=true;
        Finish();
    }
    static bool Intact() {
        if((int)target.GetValue(null)!=peer || !IsAsking) return false;
        var items=staged();
        return SameItems(offered,Identity(items)) && Preview(items)==deal.Outgoing;
    }
    internal static void Receive(int from,TradeFrame f)
    {
        if (f==null || guiFailed) return;
        if (deal==null) {
            if (f.Kind!=Step.Offer || f.Theirs!=0 || IsOpen || IsAsking || !Valid(from) ||
                JointWork.Busy || !Recovery.Modern || from!=Recovery.Partner) return;
            peer=from; deal=new Deal(); deadline=Time.unscaledTime+60;
        }
        if (from!=peer || !deal.Receive(f,Link.Host())) return;
        try { switch (f.Kind) {
            case Step.Cancel: Cancel("Напарник отменил обмен",false); break;
            case Step.Offer: allowAt=Time.unscaledTime+.5f; break;
            case Step.Accept: Decide(); break;
            case Step.Prepare:
                if(!Valid(peer) || !Recovery.Fresh(peer) || !Intact() || Time.unscaledTime>=deadline) {
                    Cancel("Обмен отменён до передачи"); return;
                }
                // Keep the prepared box reserved through the transport timeout.
                deadline=Time.unscaledTime+30;
                if(!Pack()) { Cancel("Не удалось упаковать вещи. Уменьшите предложение"); return; }
                break; // Prepared follows successful receipt of the host basket.
            case Step.Prepared: Decide(); break;
            case Step.Commit:
                // The item condition can tick while waiting. Never substitute
                // a different object or stack for one the player approved.
                try {
                    if(incoming==null || Time.unscaledTime>=deadline || !IsAsking || (int)target.GetValue(null)!=peer || !SameItems(offered,Identity(staged()))) {
                        MelonLogger.Warning("Duo trade: staged gear changed after prepare; verify both inventories");
                        Cancel("Состав вещей изменился. Сверьте оба инвентаря",false); return;
                    }
                    Finish();
                } catch(Exception e) { Fail(e); }
                break;
            case Step.Delivered: ReleaseOriginals(); break;
        } } catch(Exception e) { Fail(e); }
    }
    internal static void Tick()
    {
        try {
            if (deal==null && (!Link.Active() || guiFailed)) return;
            float now=Time.unscaledTime;
            if (deal!=null) {
                if (picking && !IsOpen) { Cancel("Обмен отменён"); return; }
                if (!Link.Active() || Link.Others()!=1 || now>=deadline || (!Locked && !Valid(peer))) {
                    Cancel("Обмен прерван"); return;
                }
                if (cancelPick) return;
            }
            if (chat() || wheel() || dialog()) return;
            if (deal!=null && !Locked && Input.GetKeyDown(KeyCode.F7)) { Cancel("Обмен отменён"); return; }
            if (picking || Radio.MenuOpen || !Application.isFocused || !Input.GetKeyDown(KeyCode.F6)) return;
            if (Held) {
                if (Locked || now<allowAt || !deal.Both || deal.Accepted) return;
                if (!Intact()) { Cancel("Предложение изменилось"); return; }
                if (blocked.Invoke(null,new object[]{null})!=null) return;
                if (!deal.Accept()) return;
                if (Link.Host()) Decide();
                else { deadline=now+20; Send(Step.Accept); }
                return;
            }
            if (!Link.Connected() || IsOpen || IsAsking || blocked.Invoke(null,new object[]{null})!=null) return;
            if(!Recovery.Modern || JointWork.Busy) { Notice("Для обмена нужны LAN Duo 1.7.0 и свободный напарник в одной локации"); return; }
            int id=aimed();
            if (!Valid(id) || (peer!=-1 && id!=peer)) {
                Notice("Подойдите к напарнику и наведите прицел на него"); return;
            }
            show(id);
            if (!IsOpen || (int)target.GetValue(null)!=id) return;
            peer=id; deal??=new Deal(); picking=true; deadline=now+90;
        } catch(Exception e) { Fail(e); }
    }
    static GUIStyle Style(int size,TextAnchor alignment,Color color)
    {
        var s=new GUIStyle(GUI.skin.label);
        s.fontSize=size; s.alignment=alignment; s.richText=false; s.wordWrap=false;
        s.normal.textColor=color;
        return s;
    }
    internal static void Draw()
    {
        if (deal==null || guiFailed) return;
        try {
            if (line==null) {
                title=Style(19,TextAnchor.MiddleCenter,new Color(.94f,.82f,.57f));
                action=Style(17,TextAnchor.MiddleCenter,Color.white);
                line=Style(16,TextAnchor.MiddleLeft,Color.white);
            }
            float w=Math.Min(Screen.width-20,1050), left=(Screen.width-w)/2, y=20;
            float height=picking ? 51 : Held ? 262 : 84;
            if (Held) y=(Screen.height-height)/2;
            Color was=GUI.color;
            try {
                GUI.color=new Color(.035f,.06f,.08f,.96f);
                GUI.DrawTexture(new Rect(left,y,w,height),Texture2D.whiteTexture);
                GUI.color=Color.white;
                void Center(string label,float top,GUIStyle style) => GUI.Label(new Rect(left,y+top,w,30),label,style);
                if (picking) {
                    Center("ОБМЕН     Переложите до 6 позиций и нажмите «Передать» для просмотра.     F7   Отмена",10,action);
                    return;
                }
                if (!Held) {
                    Center("Напарник предлагает обмен",9,title);
                    Center("Наведите прицел на напарника и нажмите F6     /     F7   Отказаться",43,action);
                    return;
                }
                Center("ОБМЕН    /    "+Math.Max(0,(int)Math.Ceiling(deadline-Time.unscaledTime))+" с",4,title);
                void Column(float offset,string heading,string text) {
                    GUI.Label(new Rect(left+offset,y+37,w/2,26),heading,title);
                    int i=0;
                    foreach(var row in text.Split('\n'))
                        GUI.Label(new Rect(left+offset+20,y+67+24*i++,w/2-34,24),row,line);
                }
                Column(0,"Вы отдаёте",deal.Outgoing);
                Column(w/2,"Вы получаете",deal.Incoming??"Напарник выбирает вещи…");
                Center(deal.Committed ? "Ждём подтверждения доставки…" : Locked ? "Ожидание решения хоста…" : (deal.Accepted ? "Ждём подтверждения напарника" :
                    deal.Both ? "F6   Подтвердить обмен" : "Ждём предложение напарника")+"     /     F7   Отмена",219,action);
            } finally { GUI.color=was; }
        } catch(Exception e) { guiFailed=true; Fail(e); }
    }
}
