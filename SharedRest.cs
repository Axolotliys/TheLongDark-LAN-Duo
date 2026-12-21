using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Il2Cpp;
using LiteNetLib.Utils;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

// RestVoteTable and RestStartData remain the authority. The extra packet
// only establishes compatibility, and cannot vote, start sleep or grant time.
internal static class SharedRest
{
    internal static bool Enabled, Mixed;
    static Func<bool> shared, sleeping, loading;
    static Func<float> waitRate=()=>GameManager.GetPassTime().m_PassTimeRealtimeSecondsPerHour;
    static Action<string> log=s=>MelonLogger.Msg(s);
    static Func<List<int>> players;
    static Action sleepButton, sendStop;
    static Action clearVotes;
    static Action<string> withdraw;
    static FieldInfo vote,requested,ourCall,table,rows,snapshot,ballots,count,startKind,startHours,
                     stop,stoppedByOther,session;
    static object sleep,wait,activeSession;
    static Type pairType;
    static int partner=-1,errors;
    static bool paired,agreed,clockReady;
    static long nextHello;
    static float secondsPerHour;
    static int clockHours;
    internal static int PendingHours(out bool sleepVote) {
        sleepVote=false;
        if(!Enabled || shared()) return 0;
        object action=vote.GetValue(null);
        sleepVote=sleep.Equals(action);
        return sleepVote || wait.Equals(action) ? Math.Clamp((int)requested.GetValue(null),0,24) : 0;
    }
    static void Warn(Exception e) { if(++errors<=4) MelonLogger.Warning("Duo rest: "+e); }
    static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(SharedRest).Method(name));
    internal static void Install(Assembly mod)
    {
        if(!Link.Installed || !Study.Enabled) throw new InvalidOperationException("Duo reading and network required");
        var r=mod.Network("TogetherRest");
        var t=mod.Network("RestVoteTable");
        var net=mod.Network("CoopNetwork");
        var result=mod.Network("RestStartData");
        var state=mod.Network("RestVotesData");
        sleep=Enum.Parse(mod.Network("RestKind"),"Sleep");
        wait=Enum.Parse(mod.Network("RestKind"),"Wait");
        vote=r.Field("s_Vote"); requested=r.Field("s_VoteHours");
        ourCall=r.Field("s_OurCall"); table=r.Field("s_Table"); rows=t.Field("_votes");
        pairType=rows.FieldType.GetGenericArguments()[1];
        snapshot=r.Field("s_Votes"); ballots=state.Field("Votes"); count=state.Field("Players");
        startKind=result.Field("Kind"); startHours=result.Field("Hours");
        stop=r.Field("s_StopRequested"); stoppedByOther=r.Field("s_StopByOthers");
        session=net.Field("s_Session");
        shared=r.Method("get_Shared").CreateDelegate<Func<bool>>();
        sleeping=r.Method("get_SharedSleep").CreateDelegate<Func<bool>>();
        loading=mod.Network("LocalPlayer").Method("SceneLoading").CreateDelegate<Func<bool>>();
        players=net.Method("VotingPlayers").CreateDelegate<Func<List<int>>>();
        sleepButton=r.Method("OnSleepTogether").CreateDelegate<Action>();
        clearVotes=t.Method("Clear").CreateDelegate<Action>(table.GetValue(null));
        sendStop=r.Method("SendStop").CreateDelegate<Action>();
        withdraw=r.Method("Withdraw").CreateDelegate<Action<string>>();
        var h=new HarmonyLib.Harmony("lan.duo.rest");
        try {
            h.Patch(r.GetNestedType("RestPressPatch",BindingFlags.NonPublic|BindingFlags.Public).Method("Prefix"),
                    prefix:Hook(nameof(Press)));
            h.Patch(r.GetNestedType("PassTimeEndPatch",BindingFlags.NonPublic|BindingFlags.Public).Method("Prefix"),
                    prefix:Hook(nameof(ValidWaitEnd)));
            h.Patch(r.Method("Vote"),prefix:Hook(nameof(CanVote)));
            h.Patch(t.Method("Vote"),prefix:Hook(nameof(AllowMixed)));
            h.Patch(t.Method("Ready"),postfix:Hook(nameof(Shorter)));
            h.Patch(r.Method("TryStart"),prefix:Hook(nameof(RequireBoth)));
            h.Patch(r.Method("OnStart"),prefix:Hook(nameof(Start)),transpiler:Hook(nameof(LocalAction)));
            h.Patch(r.Method("OnVotes"),postfix:Hook(nameof(Hint)));
            h.Patch(r.Method("FinishLocal"),prefix:Hook(nameof(Interrupt)));
            h.Patch(r.Method("OnPlayerLeft"),prefix:Hook(nameof(Left)));
            h.Patch(r.Method("EndShared"),postfix:Hook(nameof(End)));
            h.Patch(r.Method("Reset"),prefix:Hook(nameof(Reset)));
            h.Patch(mod.Network("RestSync").Method("OnBeginSleeping"),prefix:Hook(nameof(Guard)));
            h.Patch(r.Method("TiredEnough"),transpiler:Hook(nameof(TiredText)));
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }

    // 13bit's own prefixes already patch these Unity methods. Only
    // change the real duration of an approved mixed sleep, never its hours.
    internal static void InstallClock(Type clock,Type rest) {
        var h=new HarmonyLib.Harmony("lan.duo.rest.clock");
        try {
            h.Patch(rest.Method("AccelerateTimeOfDay"),prefix:Hook(nameof(SleepMinutes)));
            clockReady=true;
        } catch(Exception e) { Warn(e); }
        try {
            h.Patch(clock.Method("Accelerate"),prefix:Hook(nameof(Accelerate)));
            h.Patch(clock.Method("AccelerateTime"),prefix:Hook(nameof(AccelerateTime)));
            clockReady=true;
        } catch(Exception e) { if(!clockReady) { h.UnpatchSelf(); throw; } Warn(e); }
    }
    static void SleepMinutes(int __0,ref float __1) {
        if(clockHours>0 && __0==60*clockHours) __1=secondsPerHour*clockHours;
    }
    static void Accelerate(ref float __0,float __1) {
        if(clockHours>0 && Math.Abs(__1-clockHours)<.001f) __0=secondsPerHour*clockHours;
    }
    static void AccelerateTime(float __0,ref float __1) {
        if(clockHours>0 && Math.Abs(__0-60f*clockHours)<.01f) __1=secondsPerHour*clockHours;
    }
    // PassTime can subtract past zero using an unsigned timer at the end
    // of an ordinary wait. Do not broadcast a spurious interruption.
    internal static bool Plausible(float hours) => float.IsFinite(hours) && hours<=24.01f;
    static bool ValidWaitEnd(PassTime __0) {
        if(!shared() || __0==null) return true;
        try { return Plausible(__0.GetNumHoursRemaining()); }
        catch(Exception e) { Warn(e); return true; }
    }
    static IEnumerable<CodeInstruction> TiredText(IEnumerable<CodeInstruction> code) {
        foreach(var i in code) {
            if(i.operand is string s) {
                if(s.StartsWith("Вы не устали")) i.operand="Вы не устали. Выберите «Ждать вместе» или почитайте книгу, пока напарник спит.";
                if(s.StartsWith("You are not tired")) i.operand="You are not tired. Wait together or read a book while your partner sleeps.";
            }
            yield return i;
        }
    }
    static void End() {
        Mixed=false; clockHours=0; secondsPerHour=0;
        if(Recovery.Enabled) Recovery.ClockChanged();
    }
    static void Reset() {
        End(); paired=agreed=false; activeSession=null; partner=-1; nextHello=0;
    }
    static bool Identify(int id) {
        object current=session.GetValue(null);
        if(current==null || id<0) return false;
        if(activeSession!=current || partner!=id) {
            activeSession=current; partner=id; agreed=false; nextHello=0;
        }
        return true;
    }
    static void Hello(int id,bool answer) =>
        Link.Send(id,Link.RestHello,w=>{ w.Put((byte)1); w.Put((byte)(answer?1:0)); });
    internal static void Receive(int id,NetDataReader reader) {
        if(!clockReady || reader.AvailableBytes!=2 || reader.GetByte()!=1) return;
        int op=reader.GetByte();
        var ids=players();
        if(op>1 || ids.Count!=2 || ids[1]!=id || !Identify(id)) return;
        agreed=true;
        if(op==0) Hello(id,true);
    }
    internal static void Tick() {
        try {
            if(!Link.Active()) { if(activeSession!=null || paired) Reset(); return; }
            if(Link.Others()==0) { if(paired || activeSession!=null) Left(); return; }
            if(!Link.Connected() || loading()) {
                if(paired) CancelPair();
                return;
            }
            if(agreed && activeSession==session.GetValue(null)) return;
            if(!clockReady || Environment.TickCount64<nextHello) return;
            var ids=players();
            if(ids.Count!=2 || !Identify(ids[1])) return;
            nextHello=Environment.TickCount64+2000;
            Hello(partner,false);
        } catch(Exception e) { Warn(e); }
    }
    static bool Confirmed() => clockReady && agreed && activeSession==session.GetValue(null) &&
        Link.Connected() && !loading();
    static void CancelPair() {
        if(shared()) {
            stoppedByOther.SetValue(null,true);
            stop.SetValue(null,true);
        } else if(sleep.Equals(vote.GetValue(null)) || wait.Equals(vote.GetValue(null))) {
            withdraw("partner unavailable");
        }
        paired=false;
    }
    static void Left() {
        if(Link.Host()) clearVotes();
        if(paired || shared()) CancelPair();
        agreed=false; partner=-1; activeSession=null; nextHello=0;
    }
    static void Hint(object __0) {
        if(!agreed || shared() || ballots.GetValue(__0) is not IList list || list.Count!=1 ||
           list[0] is not ITuple v || (int)v[0]!=partner || !sleep.Equals(v[1])) return;
        int n=(int)v[2];
        if(n is <1 or >24) return;
        Link.Announce($"Partner wants to sleep for {n} h. Sleep, wait together or read. Shorter time wins.",
            $"Напарник хочет спать {n} ч. Можно спать, ждать вместе или читать. Пройдёт меньший срок.");
    }
    static bool Press(ref bool __result) {
        if(!Link.Active() || Link.Group() || (bool)ourCall.GetValue(null)) return true;
        __result=false;
        try { if(!shared()) sleepButton(); } catch(Exception e) { Warn(e); }
        return false;
    }
    // Covers other mods that call BeginSleeping directly. Forced story
    // sleep and a session without a second player retain game behaviour.
    static bool Guard(Rest __0) {
        if(!Link.Active() || Link.Group() || Link.Others()==0 || sleeping() || __0==null || !__0.IsSleeping() || __0.IsForcedSleep()) return true;
        __0.EndSleeping(true);
        return false;
    }
    static bool CanVote() {
        if(JointWork.Busy) return false;
        if(!Link.Active() || Link.Group() || Link.Others()==0) return true;
        if(shared()) return false;
        if(Confirmed()) { paired=true; return true; }
        Link.Announce("Wait for a connection and check LAN Duo on both PCs",
            "Дождитесь подключения и проверьте LAN Duo на обоих ПК");
        return false;
    }
    static bool RequireBoth(List<int> __0) {
        if(__0.Count>2) return !paired;
        if(__0.Count<2) return !paired && Link.Others()==0;
        return __0.Count==2 && Confirmed() && __0[1]==partner;
    }

    // Keep the actual action in the snapshot. 13bit's unmodified Vote
    // rejects a sleep + wait pair before the players can see each other.
    static bool AllowMixed(object __instance,int __0,object __1,int __2) {
        if(Link.Group()) return true;
        if(__2<1 || __2>24 || (!sleep.Equals(__1) && !wait.Equals(__1))) return true;
        var items=(IDictionary)rows.GetValue(__instance);
        bool mixed=false;
        foreach(DictionaryEntry entry in items) {
            if((int)entry.Key==__0) continue;
            var other=(ITuple)entry.Value;
            if((sleep.Equals(__1) && wait.Equals(other[0])) || (wait.Equals(__1) && sleep.Equals(other[0]))) mixed=true;
        }
        if(!mixed) return true;
        items[__0]=Activator.CreateInstance(pairType,new object[]{__1,__2});
        return false; // RestRefusal.None
    }
    static void Shorter(object __instance,IReadOnlyCollection<int> __0,ref int __2,ref bool __result) {
        if(!__result || __0.Count!=2) return;
        var items=(IDictionary)rows.GetValue(__instance);
        int min=24;
        bool hasSleep=false;
        foreach(int id in __0) {
            if(items[id] is not ITuple row || (int)row[1] is <1 or >24 ||
               (!sleep.Equals(row[0]) && !wait.Equals(row[0]))) { __result=false; return; }
            if(sleep.Equals(row[0])) hasSleep=true;
            min=Math.Min(min,(int)row[1]);
        }
        if(hasSleep) __2=min;
    }
    // Never execute a partner's action. Verify the last authoritative
    // two-vote snapshot against our still-open request and the start packet.
    internal static bool Resolve(object state,object packet,List<int> ids,object mine,int wanted,out bool mixed) {
        mixed=false;
        if(ids.Count!=2 || ids[0]==ids[1] || (int)count.GetValue(state)!=2 ||
            ballots.GetValue(state) is not IList list || list.Count!=2) return false;
        ITuple local=null,other=null;
        foreach(ITuple v in list) {
            if((int)v[2] is <1 or >24 || (!sleep.Equals(v[1]) && !wait.Equals(v[1]))) return false;
            if((int)v[0]==ids[0]) local=v;
            if((int)v[0]==ids[1]) other=v;
        }
        if(local==null || other==null || !mine.Equals(local[1]) || wanted!=(int)local[2]) return false;
        object announced=startKind.GetValue(packet);
        if(!announced.Equals(local[1]) && !announced.Equals(other[1])) return false;
        int common=(int)startHours.GetValue(packet);
        bool different=!mine.Equals(other[1]);
        int expected=different || sleep.Equals(mine) ? Math.Min(wanted,(int)other[2]) : Math.Max(wanted,(int)other[2]);
        if(common!=expected) return false;
        mixed=different;
        return true;
    }
    // The start packet is passed by value. Apply the verified local action
    // to the stack copy, leaving the network packet untouched.
    static IEnumerable<CodeInstruction> LocalAction(IEnumerable<CodeInstruction> instructions,ILGenerator generator) {
        var original=generator.DefineLabel();
        yield return new CodeInstruction(OpCodes.Ldsfld,typeof(SharedRest).Field(nameof(Mixed)));
        yield return new CodeInstruction(OpCodes.Brfalse_S,original);
        yield return new CodeInstruction(OpCodes.Ldarga_S,(byte)0);
        yield return new CodeInstruction(OpCodes.Ldsfld,vote);
        yield return new CodeInstruction(OpCodes.Stfld,startKind);
        yield return new CodeInstruction(OpCodes.Nop).WithLabels(original);
        foreach(var i in instructions) yield return i;
    }
    static bool Start(object __0) {
        if(Link.Group() && !paired && !shared()) return true;
        if(!paired && Link.Others()==0) return true;
        if(shared()) return false;
        object packet=__0,mine=vote.GetValue(null);
        try {
            var ids=players();
            if(Confirmed() && ids.Count==2 && ids[1]==partner && paired &&
               Resolve(snapshot.GetValue(null),packet,ids,mine,(int)requested.GetValue(null),out bool mixed)) {
                int common=(int)startHours.GetValue(packet);
                if(mixed && sleep.Equals(mine)) {
                    float rate=waitRate();
                    if(!float.IsFinite(rate) || rate<=0 || rate>60) throw new InvalidOperationException("Invalid rest rate");
                    secondsPerHour=rate; clockHours=common;
                }
                Mixed=mixed;
                // OnStart copies s_VoteHours to s_OwnHours and chooses the
                // larger sleep duration. Cap it before the game begins.
                requested.SetValue(null,common);
                log($"Duo rest confirmed, local={mine}, hours={common}, mixed={mixed}");
                return true;
            }
        } catch(Exception e) { Warn(e); }
        End();
        sendStop();
        withdraw("rest request changed");
        return false;
    }
    static bool Interrupt() {
        if(!sleeping()) return true;
        var rest=GameManager.GetRestComponent();
        if(rest!=null && rest.IsSleeping()) rest.EndSleeping(true);
        return false;
    }
}
