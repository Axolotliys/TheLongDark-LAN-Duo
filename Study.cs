using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Il2Cpp;
using LiteNetLib.Utils;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

// A reader casts a normal 13bit Wait vote. Only the local read button can
// arm the book. The extra message is a hint, never a command to skip time.
internal static class Study
{
    internal static bool Enabled;
    static Func<List<int>> voters;
    static Func<bool> loading,shared,waiting,own;
    static FieldInfo vote,table,entries,kind,duration,begun,stop;
    static Action<string> withdraw;
    static Action sendStop,end,markSkipped;
    static MethodInfo cast;
    static object wait;
    static Panel_Inventory_Examine panel;
    static IntPtr book;
    static int hours,remote,peer=-1;
    internal static int Requested=>hours;
    static bool sent,running,replay,mismatch;
    static float deadline,remoteUntil,hp,originalSeconds,finishAt;
    static GUIStyle banner;
    static int errors;

    internal static void Install(Assembly mod)
    {
        if(!Link.Installed) throw new InvalidOperationException("Duo network missing");
        var rest=mod.Network("TogetherRest");
        voters=mod.Network("CoopNetwork").Method("VotingPlayers").CreateDelegate<Func<List<int>>>();
        loading=mod.Network("LocalPlayer").Method("SceneLoading").CreateDelegate<Func<bool>>();
        shared=rest.Method("get_Shared").CreateDelegate<Func<bool>>();
        waiting=rest.Method("get_WaitingForPartner").CreateDelegate<Func<bool>>();
        own=mod.Network("RestSync").Method("get_OwnSkip").CreateDelegate<Func<bool>>();
        vote=rest.Field("s_Vote"); table=rest.Field("s_Table");
        entries=mod.Network("RestVoteTable").Field("_votes");
        kind=rest.Field("s_SharedKind"); duration=rest.Field("s_SharedHours");
        begun=rest.Field("s_SharedBegun"); stop=rest.Field("s_StopRequested");
        withdraw=rest.Method("Withdraw").CreateDelegate<Action<string>>();
        sendStop=rest.Method("SendStop").CreateDelegate<Action>();
        end=rest.Method("EndShared").CreateDelegate<Action>();
        markSkipped=mod.Network("WorkSync").Method("MarkSkipped").CreateDelegate<Action>();
        wait=Enum.Parse(mod.Network("RestKind"),"Wait");
        cast=rest.Method("Vote");
        var h=new HarmonyLib.Harmony("lan.duo.books");
        HarmonyMethod Hook(string name)=>new HarmonyMethod(typeof(Study).Method(name));
        try {
            h.Patch(rest.Method("OnStart"),transpiler:Hook(nameof(Redirect)),postfix:Hook(nameof(Started)));
            h.Patch(rest.Method("CheckVote"),prefix:Hook(nameof(Check)));
            h.Patch(rest.Method("TryStart"),prefix:Hook(nameof(Compatible)));
            h.Patch(rest.Method("UpdateShared"),prefix:Hook(nameof(Update)));
            h.Patch(rest.Method("Reset"),prefix:Hook(nameof(Reset)));
            h.Patch(mod.Network("WorkSync").Method("ExamineBusy"),postfix:Hook(nameof(ReadButton)));
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }
    static void Warn(Exception e) { if(++errors<=4) MelonLogger.Warning("Duo reading: "+e); }
    static bool Check()=>!sent;
    static void Notify(int id,int value) =>
        Link.Send(id,Link.Reading,w=>{w.Put((byte)1);w.Put((byte)value);});
    internal static void Receive(int id,NetDataReader r)
    {
        if(r.AvailableBytes!=2 || r.GetByte()!=1) return;
        int n=r.GetByte();
        if(n==255) { if(sent && !running && id==peer) mismatch=true; return; }
        if(n>24) return;
        remote=n; remoteUntil=Time.unscaledTime+62;
    }
    static void ReadButton(Panel_Inventory_Examine __0,string __1,ref bool __result)
    {
        if(__result || replay || __1!="read" || !Link.Active() || Link.Group()) return;
        __result=true;
        try {
            if(JointWork.Busy) return;
            if(running) return;
            if(hours!=0) { Cancel(); return; }
            if(!Available() || loading() || shared() || waiting() || own()) {
                Link.Announce("Finish the current wait or reconnect first","Дождитесь окончания перемотки или восстановления связи");
                return;
            }
            var ids=voters();
            if(ids.Count!=2 && !(ids.Count==1 && SoloHost())) return;
            if(__0==null || !__0.IsEnabled() || __0.m_GearItem==null) return;
            var item=__0.m_GearItem.m_ResearchItem;
            if(item==null || item.IsResearchComplete() || __0.MaybeAbortReadingWithHUDMessage()) return;
            int n=__0.m_HoursToRead;
            if(n<1 || n>24 || n>item.GetHoursResearchRemaining()) return;
            hp=GameManager.GetConditionComponent().m_CurrentHP;
            deadline=Time.unscaledTime+60; peer=ids.Count==1?-1:ids[1];
            panel=__0; book=panel.m_GearItem.Pointer; hours=n;
        } catch(Exception e) { Warn(e); }
    }
    internal static bool SoloHost()=>Link.Host() && Link.Others()==0 && Link.Ready();
    static bool Available()=>Link.Connected() || SoloHost();
    static bool ReaderConnected()=>peer<0?SoloHost():Link.Connected();
    static bool Ready() {
        if(!ReaderConnected() || loading() || own() || mismatch || Time.unscaledTime>=deadline ||
            panel==null || !panel.IsEnabled() || panel.m_ReadInProgress || panel.m_HarvestInProgress ||
            panel.m_RepairInProgress || panel.m_CleanInProgress || panel.m_SharpenInProgress ||
            panel.m_HoursToRead!=hours || panel.m_GearItem==null || panel.m_GearItem.Pointer!=book ||
            GameManager.GetConditionComponent().m_CurrentHP<hp-1f ||
            GameManager.GetPlayerManagerComponent().GetControlMode()==PlayerControlMode.Struggle) return false;
        var ids=voters();
        return peer<0 ? ids.Count==1 : ids.Count==2 && ids[1]==peer;
    }
    static void Reset() {
        remote=0;
        try { if(running && panel!=null && panel.m_ReadInProgress) panel.OnProgressBarCancel(); }
        catch(Exception e) { Warn(e); }
        finally { Clear(); }
    }
    static void Clear() {
        try { if(running && panel!=null) panel.m_ReadTimeSeconds=originalSeconds; }
        catch(Exception e) { Warn(e); }
        panel=null; hours=0; peer=-1; sent=running=mismatch=false;
    }
    static void Cancel() {
        bool tell=sent && !running;
        int id=peer;
        bool different=mismatch;
        Clear();
        if(tell && wait.Equals(vote.GetValue(null))) withdraw("reading cancelled");
        if(tell && id>=0 && Link.Connected()) Notify(id,0);
        if(different) Link.Announce("Choose the same hours","Выберите одинаковое число часов");
    }
    internal static void Tick()
    {
        if(hours==0 && remote==0) return;
        try {
            if(remote>0 && (!Link.Connected() || loading() || Time.unscaledTime>remoteUntil)) remote=0;
            if(hours==0) return;
            if(running) { if(!shared() || !ReaderConnected() || loading()) Finish(true); return; }
            if(!Ready() || shared() || (sent ? !wait.Equals(vote.GetValue(null)) : waiting())) { Cancel(); return; }
            if(!sent) {
                sent=true;
                if(peer>=0) Notify(peer,hours);
                cast.Invoke(null,new object[]{wait,hours,null});
            }
        } catch(Exception e) {
            Warn(e);
            try { if(running) Finish(true); else Cancel(); } catch { Clear(); }
        }
    }
    // Normal waits can choose the longest vote. A book has a fixed duration.
    internal static bool Different(object votes,List<int> ids)
    {
        var rows=(IDictionary)entries.GetValue(votes);
        int n=0;
        foreach(int id in ids) {
            if(rows[id] is not ITuple row || !wait.Equals(row[0])) return false;
            if(n!=0 && n!=(int)row[1]) return true;
            n=(int)row[1];
        }
        return false;
    }
    static bool Compatible(List<int> __0) {
        if(!sent && remote==0) return true;
        if(sent && peer<0 && __0.Count==1 && !mismatch) return SoloHost();
        if(__0.Count!=2 || mismatch) return false;
        if(!Different(table.GetValue(null),__0)) return true;
        if(remote!=0) Notify(__0[1],255);
        if(sent) mismatch=true;
        else Link.Announce("Choose the same hours","Выберите одинаковое число часов");
        return false;
    }
    // Redirect just the rest UI call after 13bit has accepted both votes
    // and entered Shared. Leave sleep, ordinary waits and solo play alone.
    static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> instructions) {
        int count=0;
        foreach(var i in instructions) {
            if(i.operand is MethodInfo m && m.Name=="GetPanel" && m.ReturnType==typeof(Panel_Rest) &&
               m.IsStatic && m.GetParameters().Length==0) {
                i.operand=typeof(Study).Method(nameof(PanelForStart)); count++;
            }
            yield return i;
        }
        if(count!=1) throw new InvalidOperationException("Unexpected 13bit rest method");
    }
    static void Started() { if(shared()) remote=0; }
    internal static bool CanReadFor(int selected,int common,bool mixed) =>
        common>=1 && common<=selected && (mixed || common==selected);
    static Panel_Rest PanelForStart()
    {
        if(!sent) return InterfaceManager.GetPanel<Panel_Rest>();
        try {
            int common=(int)duration.GetValue(null);
            if(!Ready() || !wait.Equals(kind.GetValue(null)) || !CanReadFor(hours,common,SharedRest.Mixed))
                throw new InvalidOperationException("Reading request changed");
            if(common!=hours) { panel.m_HoursToRead=common; hours=common; }
            float seconds=GameManager.GetPassTime().m_PassTimeRealtimeSecondsPerHour*hours;
            if(!float.IsFinite(seconds) || seconds<=0) throw new InvalidOperationException("Invalid wait duration");
            originalSeconds=panel.m_ReadTimeSeconds;
            running=true;
            panel.m_ReadTimeSeconds=seconds;
            finishAt=Time.unscaledTime+seconds;
            replay=true;
            try { panel.OnRead(); } finally { replay=false; }
            if(!panel.m_ReadInProgress) { Finish(true); return null; }
            markSkipped();
            begun.SetValue(null,true);
            MelonLogger.Msg("Duo shared reading started, hours="+hours);
        } catch(Exception e) { Warn(e); Finish(true); }
        return null;
    }
    static void Finish(bool abort) {
        try {
            if(abort && shared() && !(bool)stop.GetValue(null) && Link.Connected()) sendStop();
            if(abort && running && panel!=null && panel.m_ReadInProgress) panel.OnProgressBarCancel();
        } catch(Exception e) { Warn(e); }
        finally { Clear(); remote=0; if(shared()) end(); }
    }
    static bool Update() {
        if(!running) return true;
        try {
            bool early=Time.unscaledTime+.3f<finishAt;
            if(panel==null || !panel.m_ReadInProgress) Finish(early);
            else if(((bool)stop.GetValue(null) && early) || !ReaderConnected() || loading() ||
                Time.unscaledTime>finishAt+5f) Finish(true);
        } catch(Exception e) { Warn(e); Finish(true); }
        return false;
    }
    internal static void Draw() {
        if(running || (hours==0 && remote==0)) return;
        try {
            if(banner==null) {
                banner=new GUIStyle(GUI.skin.box);
                banner.fontSize=16; banner.alignment=TextAnchor.MiddleCenter;
                banner.normal.textColor=Color.white;
            }
            string s=hours>0?$"Чтение • {hours} ч • ждём напарника • {Math.Max(0,(int)Math.Ceiling(deadline-Time.unscaledTime))} с\nЗакройте книгу, чтобы отменить":
                $"Напарник хочет читать • {remote} ч\nМожно поспать, ждать вместе или читать свою книгу столько же";
            GUI.Box(new Rect(Screen.width*.5f-330,Screen.height*.08f,660,60),s,banner);
        } catch(Exception e) { Warn(e); }
    }
}
