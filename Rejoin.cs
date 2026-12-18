using System;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

// Let the stock 13bit disconnect flow finish saving and returning to the
// menu. A retry never supplies a save name to the game or creates a slot.
internal static class Rejoin
{
    internal static bool Enabled;
    static FieldInfo session,address,port,hostInfo,worldId,info,connecting,reason,net,timeout,ping;
    static MethodInfo book,find,slot,forceQuit;
    static Func<bool> inWorld,loading,busy,quitting,dialog;
    static Func<string,bool> exists;
    static Action connect,leave;
    static Action<string> message;
    static string host,world,character;
    static int oldPort;
    static int attempts;
    static string interruptedWorld;
    internal static int Delay(int tried)=>tried switch { 0=>6,1=>10,2=>18,_=>0 };
    static long expires,due,noticeAt;
    static bool automatic,calling,quit;
    static HarmonyMethod Hook(string s)=>new HarmonyMethod(typeof(Rejoin).Method(s));
    internal static void Install(Assembly mod) {
        var n=mod.Network("CoopNetwork"); var s=mod.Network("CoopSession");
        var m=mod.Network("MultiplayerMenu"); var join=mod.Network("CoopJoin");
        var config=mod.Network("NetworkSettings"); var save=mod.Network("GameSave");
        var lite=mod.GetType("LiteNetLib.LiteNetManager",true);
        var exit=mod.GetType("TLDMultiplayer.Features.PauseQuit.PauseQuit",true);
        timeout=lite.Field("DisconnectTimeout"); ping=lite.Field("PingInterval");
        session=n.Field("s_Session"); net=s.Field("_net");
        address=config.Field("HostAddress"); port=config.Field("Port");
        hostInfo=n.Field("s_HostWorld"); worldId=mod.Network("WorldInfoData").Field("WorldId");
        info=join.Field("s_Info"); connecting=m.Field("s_Connecting");
        reason=mod.GetType("LiteNetLib.DisconnectInfo",true).Field("Reason");
        book=join.Method("get_Book"); find=mod.Network("CoopSaveBook").Method("Find");
        slot=mod.Network("CoopSave").Method("get_Slot");
        exists=join.Method("SlotExists").CreateDelegate<Func<string,bool>>();
        inWorld=join.Method("get_InCoopWorld").CreateDelegate<Func<bool>>();
        loading=mod.Network("LocalPlayer").Method("SceneLoading").CreateDelegate<Func<bool>>();
        busy=save.Method("SaveBusy").CreateDelegate<Func<bool>>();
        quitting=save.Method("get_Quitting").CreateDelegate<Func<bool>>();
        dialog=m.Method("get_DialogOpen").CreateDelegate<Func<bool>>();
        connect=m.Method("ConnectNow").CreateDelegate<Action>();
        leave=n.Method("LeaveNow").CreateDelegate<Action>();
        message=m.Method("ShowMessage").CreateDelegate<Action<string>>();
        forceQuit=typeof(LoaderConfig.CoreConfig).Method("set_ForceQuit");
        var h=new HarmonyLib.Harmony("lan.duo.rejoin");
        try {
            h.Patch(s.Method("CreateManager"),postfix:Hook(nameof(Tune)));
            h.Patch(s.Method("OnPeerDisconnected"),prefix:Hook(nameof(Lost)));
            h.Patch(join.Method("Begin"),prefix:Hook(nameof(CheckWorld)));
            h.Patch(m.Method("ConnectNow"),prefix:Hook(nameof(Manual)));
            h.Patch(m.Method("Disconnect"),prefix:Hook(nameof(Clear)));
            h.Patch(join.Method("LeaveWorld"),prefix:Hook(nameof(Clear)));
            h.Patch(exit.Method("QuitGame"),prefix:Hook(nameof(Clear)));
            h.Patch(exit.Method("StartKillTimer"),prefix:Hook(nameof(Closing)));
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }
    static void Tune(object __instance) {
        var manager=net.GetValue(__instance);
        if(manager==null) return;
        timeout.SetValue(manager,Math.Max((int)timeout.GetValue(manager),25000));
        ping.SetValue(manager,Math.Clamp((int)ping.GetValue(manager),250,600));
    }
    static void Clear() { host=world=character=null; automatic=false; attempts=0; expires=due=noticeAt=0; }
    static void Manual() { if(!calling) Clear(); }
    static string Address()=>((MelonPreferences_Entry<string>)address.GetValue(null)).Value;
    static int Port()=>((MelonPreferences_Entry<int>)port.GetValue(null)).Value;
    static string SlotOf(string id) {
        if(string.IsNullOrEmpty(id)) return null;
        var found=find.Invoke(book.Invoke(null,null),new object[]{id});
        return found==null?null:(string)slot.Invoke(found,null);
    }
    internal static bool Retry(string why,bool client,bool joined,bool leaving) =>
        client && joined && !leaving && (why=="Timeout" || why=="HostUnreachable" || why=="NetworkUnreachable");
    static void Lost(object __instance,object __1) {
        if(quit || __instance!=session.GetValue(null) || Link.Host()) return;
        try {
            string why=reason.GetValue(__1).ToString();
            if(why=="ConnectionFailed" && Link.Unreachable()) why="HostUnreachable";
            if(automatic) {
                if(!Retry(why,true,true,false) && why!="ConnectionFailed") Clear();
                return;
            }
            if(!Link.Active() || !Retry(why,true,inWorld(),quitting())) return;
            Clear();
            string id=(string)worldId.GetValue(info.GetValue(null));
            string key=SlotOf(id), ip=Address();
            if(string.IsNullOrEmpty(key) || !Lan.IsLocalAddress(ip)) return;
            interruptedWorld=world=id; character=key; host=ip; oldPort=Port();
            expires=Environment.TickCount64+180000;
            MelonLogger.Msg("Duo reconnect pending after network interruption");
        } catch(Exception e) { Clear(); MelonLogger.Warning("Duo connection: "+e.Message); }
    }
    internal static bool Same(string original,string received,string before,string current,bool available)=>
        !string.IsNullOrEmpty(original) && original==received && !string.IsNullOrEmpty(before) && before==current && available;
    static bool CheckWorld() {
        if(!automatic) {
            var description=hostInfo.GetValue(null);
            if(interruptedWorld!=null && description!=null && (string)worldId.GetValue(description)==interruptedWorld)
                Recovery.VerifyAfterJoin();
            interruptedWorld=null;
            return true;
        }
        bool valid=false;
        try {
            var desc=hostInfo.GetValue(null);
            string id=desc==null?null:(string)worldId.GetValue(desc);
            valid=Environment.TickCount64<expires && host==Address() && oldPort==Port() &&
                Same(world,id,character,SlotOf(id),exists(character));
        } catch { valid=false; }
        Clear();
        interruptedWorld=null;
        if(valid) { Recovery.VerifyAfterJoin(); return true; }
        leave();
        message("LAN Duo • Изменился мир или недоступен прежний персонаж. Автовход отменён.");
        return false;
    }
    internal static void Tick() {
        if(host==null || quit) return;
        try {
            long now=Environment.TickCount64;
            if(automatic) {
                if(!(bool)connecting.GetValue(null) && !Link.Active()) {
                    if(Delay(attempts)==0 || now>=expires) Clear();
                    else { automatic=false; due=noticeAt=0; }
                }
                return;
            }
            if(now>=expires || host!=Address() || oldPort!=Port()) { Clear(); return; }
            if(Link.Active() || (bool)connecting.GetValue(null)) { Clear(); return; }
            if(inWorld() || quitting() || !GameManager.IsMainMenuActive() || loading() || busy() || dialog() || !Application.isFocused) {
                if(due!=0 && !GameManager.IsMainMenuActive()) Clear();
                due=0; return;
            }
            if(Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Mouse0) || Input.GetKeyDown(KeyCode.Return)) { Clear(); return; }
            if(due==0) due=now+Delay(attempts)*1000L;
            if(now<due) {
                if(now>=noticeAt) {
                    int t=(int)((due-now+999)/1000);
                    Link.Announce($"Reconnect in {t} s • Esc to cancel",$"Переподключение {attempts+1}/3 через {t} с • Esc — отмена");
                    noticeAt=now+1000;
                }
                return;
            }
            if(!Lan.IsLocalAddress(host) || !exists(character)) { Clear(); return; }
            attempts++; automatic=calling=true;
            try { connect(); } finally { calling=false; }
        } catch(Exception e) { Clear(); MelonLogger.Warning("Duo retry cancelled: "+e.Message); }
    }
    // 13bit invokes StartKillTimer only on explicit Exit Game, after saving
    // and loading the main menu. Use MelonLoader's own end-of-shutdown fix
    // for that process only, leaving normal Steam launches untouched.
    static void Closing() {
        Clear();
        try {
            if(!GameManager.IsMainMenuActive() || loading() || busy() || Link.Active()) return;
            quit=true;
            JointWork.Reset();
            Radio.Shutdown();
            forceQuit.Invoke(LoaderConfig.Current.Loader,new object[]{true});
            MelonLogger.Msg("Duo exit: menu reached, audio closed, MelonLoader quit fix enabled");
        } catch(Exception e) { MelonLogger.Warning("Duo quit fallback: "+e.Message); }
    }
}
