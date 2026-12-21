using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Il2Cpp;
using LiteNetLib.Utils;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

// The worker must press the same button again after the partner agrees.
// Never replay an old menu click or grant the partner a crafted item.
internal static class JointWork {
    enum Phase { None, Requested, Invited, Ready, Waiting, Worker, Observer }
    const byte Ask=1, Accept=2, Rate=3, End=4;
    static Phase phase;
    static int partner=-1,token,kind,seq,errors;
    static long deadline,nextNotice,nextRate,start;
    static IntPtr panel;
    static bool solo,accelerated,leased;
    static float baseline,applied,hp;
    static TimeOfDay timer;
    static Func<bool> shared;
    static Action mark;
    internal static bool Enabled;
    internal static bool Busy=>phase!=Phase.None;
    static HarmonyMethod Hook(string method)=>new HarmonyMethod(typeof(JointWork).Method(method));
    static readonly string[] names={"","Крафт","Ремонт","Разделка туши","Четвертование","Рубка или разбор","Разбор вещи"};
    internal static void Install(Assembly mod) {
        var work=mod.Network("WorkSync");
        shared=mod.Network("TogetherRest").Method("get_Shared").CreateDelegate<Func<bool>>();
        mark=work.Method("MarkSkipped").CreateDelegate<Action>();
        var h=new HarmonyLib.Harmony("lan.duo.work");
        try {
            h.Patch(work.Method("AllowGameTimeSkip"),transpiler:Hook(nameof(IncludeWork)));
            h.Patch(work.Method("LateUpdate"),transpiler:Hook(nameof(IncludeWork)));
            h.Patch(work.Method("Begin"),postfix:Hook(nameof(Started)));
        } catch { h.UnpatchSelf(); throw; }
    }
    // Retain 13bit's bookkeeping, and bypass only the personal clock rewind.
    static IEnumerable<CodeInstruction> IncludeWork(IEnumerable<CodeInstruction> code) {
        int changes=0;
        foreach(var op in code) {
            if(op.operand is MethodInfo m && m.Name=="get_Shared" && m.DeclaringType.Name=="TogetherRest") {
                op.operand=typeof(JointWork).Method(nameof(UsingSharedClock)); changes++;
            }
            yield return op;
        }
        if(changes!=1) throw new InvalidOperationException("Work clock signature changed");
    }
    static bool UsingSharedClock()=>phase is Phase.Worker or Phase.Observer || shared();
    static void Started() { if(phase==Phase.Worker) mark(); }
    internal static void Targets(Action<Type,string,string> Add) {
            Add(typeof(Panel_Crafting),"OnBeginCrafting",nameof(Craft));
            Add(typeof(Panel_BodyHarvest),"OnHarvest",nameof(Harvest));
            Add(typeof(Panel_BodyHarvest),"OnQuarter",nameof(Quarter));
            Add(typeof(Panel_BreakDown),"OnBreakDown",nameof(Break));
            Add(typeof(Panel_Repair),"OnRepair",nameof(Repair));
            Add(typeof(Panel_Inventory_Examine),"OnRepair",nameof(Mend));
            Add(typeof(Panel_Milling),"OnRepair",nameof(Mill));
            Add(typeof(Panel_Harvest),"OnHarvest",nameof(Scrap));
            Add(typeof(Panel_Inventory_Examine),"OnHarvest",nameof(Salvage));
    }
    internal static void Buttons() {
        var h=new HarmonyLib.Harmony("lan.duo.work.ui");
        try {
            Targets((type,method,hook)=>{
                var p=Hook(hook); p.priority=Priority.First;
                h.Patch(type.Method(method),prefix:p);
            });
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }
    static bool Craft(Panel_Crafting __instance)=>Press(1,__instance.Pointer);
    static bool Repair(Panel_Repair __instance)=>Press(2,__instance.Pointer);
    static bool Mend(Panel_Inventory_Examine __instance)=>Press(2,__instance.Pointer);
    static bool Mill(Panel_Milling __instance)=>Press(2,__instance.Pointer);
    static bool Harvest(Panel_BodyHarvest __instance)=>Press(3,__instance.Pointer);
    static bool Quarter(Panel_BodyHarvest __instance)=>Press(4,__instance.Pointer);
    static bool Break(Panel_BreakDown __instance)=>Press(5,__instance.Pointer);
    static bool Scrap(Panel_Harvest __instance)=>Press(6,__instance.Pointer);
    static bool Salvage(Panel_Inventory_Examine __instance)=>Press(6,__instance.Pointer);
    static void Note(string s)=>Link.Announce("LAN Duo • "+s,"LAN Duo • "+s);
    static void Warn(Exception e) { if(++errors<5) MelonLogger.Warning("Duo work: "+e); }
    static bool Free() {
        if(!Recovery.Controls || InterfaceManager.IsOverlayActiveImmediate() || GameManager.m_IsPaused) return false;
        var player=GameManager.GetPlayerManagerComponent();
        return player!=null && player.GetControlMode()==PlayerControlMode.Normal;
    }
    static bool Press(int action,IntPtr owner) {
        if(!Enabled || !Link.Active() || (Link.Group() && !Busy)) return true;
        try {
            long now=Environment.TickCount64;
            if(phase==Phase.Worker) return action==kind && panel!=owner && now-start<150;
            if(!Link.Ready() || shared() || Exchange.Busy || Study.Requested!=0 || Recovery.Resyncing) return false;
            if(!Busy && Link.Host() && Link.Others()==0) {
                solo=true; kind=action; panel=owner; return Run(now);
            }
            if(!Link.Connected() || !Recovery.CanWork) {
                Note("Нужны свободный напарник и версия 1.7.0 у обоих"); return false;
            }
            if(phase==Phase.Ready && panel==owner && kind==action && now<deadline && partner==Recovery.Partner)
                return Run(now);
            if(Busy) { Note("Дождитесь ответа или нажмите F7 для отмены"); return false; }
            kind=action; panel=owner; partner=Recovery.Partner; token=System.Random.Shared.Next(1,int.MaxValue);
            phase=Phase.Requested; deadline=now+45000; nextNotice=now+4000;
            Send(Ask); Note(names[kind]+" • ждём F9 от напарника. F7 — отменить");
        } catch(Exception e) { Warn(e); Reset(); }
        return false;
    }
    static bool Run(long now) {
        timer=GameManager.GetTimeOfDayComponent();
        if(timer==null || timer.IsTimeLapseActive()) { Stop(true); return false; }
        baseline=timer.GetDayLengthScale();
        if(!float.IsFinite(baseline) || baseline<=0) { Stop(true); return false; }
        phase=Phase.Worker; start=now; deadline=now+4000;
        return true;
    }
    static void Send(byte op,float scale=0) {
        if(partner<0 || !Link.Active()) return;
        int k=kind,id=token,n=++seq;
        Link.Send(partner,Link.Work,w=>Write(w,op,k,id,n,scale));
    }
    internal static void Write(NetDataWriter w,byte op,int action,int id,int n,float scale) {
        w.Put((byte)1); w.Put(op); w.Put((byte)action); w.Put(id); w.Put(n); w.Put(scale);
    }
    internal static bool Valid(int op,int action,int id,int n,float scale) =>
        op is >=1 and <=4 && action is >=1 and <=6 && id>0 && n>0 &&
        (op==Rate ? scale>=.0001f && scale<1f : scale==0);
    internal static bool Allowed(int state,int op,bool matches,bool newer) =>
        op==Ask ? state==0 : matches && (op==End ? state!=0 : op==Accept ? state==1 :
            op==Rate && state is 4 or 6 && newer);
    static int received;
    internal static void Receive(int sender,NetDataReader r) {
        if(r.AvailableBytes!=15 || r.GetByte()!=1 || sender!=Recovery.Partner) return;
        int op=r.GetByte(),action=r.GetByte(),id=r.GetInt(),n=r.GetInt(); float ratio=r.GetFloat();
        if(op==Ask && phase==Phase.Requested && !Link.Host() && Valid(op,action,id,n,ratio)) Reset();
        if(!Valid(op,action,id,n,ratio) || !Allowed((int)phase,op,sender==partner && token==id && kind==action,n>received)) return;
        try {
            long now=Environment.TickCount64;
            if(op==End) { Stop(false); return; }
            if(!Recovery.CanWork || (Busy && now>=deadline)) return;
            if(op==Ask) {
                phase=Phase.Invited; token=id; kind=action; partner=sender; deadline=now+45000; nextNotice=0;
            } else if(op==Accept) {
                phase=Phase.Ready; deadline=now+12000; nextNotice=0;
            } else {
                if((phase==Phase.Waiting && !Free()) || !Safe()) { Stop(true); return; }
                received=n;
                if(!leased) {
                    timer=GameManager.GetTimeOfDayComponent();
                    if(timer==null || timer.IsTimeLapseActive()) { Stop(true); return; }
                    baseline=timer.GetDayLengthScale();
                    if(baseline<=0 || !float.IsFinite(baseline)) { Stop(true); return; }
                    timer.TimeLapseBegin(); leased=true;
                    phase=Phase.Observer; start=now;
                }
                applied=baseline*ratio;
                timer.SetDayLengthScale(applied);
                deadline=now+900;
            }
        } catch(Exception e) { Warn(e); Reset(); }
    }
    static bool Safe() {
        var player=GameManager.GetPlayerManagerComponent();
        var body=GameManager.GetConditionComponent();
        return body!=null && body.m_CurrentHP>=hp-1 && player!=null &&
            player.GetControlMode()!=PlayerControlMode.Struggle && !GameManager.m_IsPaused;
    }
    internal static void Reset() {
        try {
            if(leased && timer!=null) {
                try {
                    if(Math.Abs(timer.GetDayLengthScale()-applied)<.00001f) timer.SetDayLengthScale(baseline);
                } finally { timer.TimeLapseEnd(); }
            }
        } catch(Exception e) { Warn(e); }
        timer=null; phase=Phase.None; partner=-1; panel=IntPtr.Zero;
        seq=received=token=kind=0; deadline=nextRate=nextNotice=start=0;
        leased=accelerated=solo=false;
    }
    static void Stop(bool notify) {
        bool worked=phase is Phase.Worker or Phase.Observer;
        try { if(notify && !solo && partner==Recovery.Partner) Send(End); }
        finally { Reset(); if(worked && Recovery.Enabled) Recovery.ClockChanged(); }
    }
    internal static void Tick() {
        if(!Busy) return;
        try {
            long now=Environment.TickCount64;
            if(!Link.Active() || !Link.Ready() || now>=deadline || (solo?Link.Others()!=0:
                !Link.Connected() || partner!=Recovery.Partner || !Recovery.CanWork)) { Stop(true); return; }
            if(!solo && Recovery.Controls && Input.GetKeyDown(KeyCode.F7) && phase!=Phase.Worker) { Stop(true); return; }
            if(phase==Phase.Worker) {
                if(timer==null) { Stop(true); return; }
                float ratio=timer.GetDayLengthScale()/baseline;
                if(Valid(Rate,kind,1,1,ratio)) {
                    if(!accelerated) { mark(); deadline=now+180000; accelerated=true; }
                    if(!solo && now>=nextRate) { Send(Rate,ratio); nextRate=now+140; }
                } else if(accelerated) Stop(true);
                return;
            }
            if(phase is Phase.Waiting or Phase.Observer) {
                if(!Safe() || (phase==Phase.Observer && now-start>180000)) Stop(true);
                return;
            }
            if(phase==Phase.Invited && Free() && Input.GetKeyDown(KeyCode.F9)) {
                hp=GameManager.GetConditionComponent().m_CurrentHP;
                phase=Phase.Waiting; deadline=now+17000; Send(Accept);
                Note("Ожидание подтверждено • оставайтесь в безопасности. F7 — отменить"); return;
            }
            if(now<nextNotice) return;
            nextNotice=now+3500;
            Note(names[kind]+(phase==Phase.Invited?" • закройте меню. F9 — ждать, F7 — отказ":
                phase==Phase.Ready?" • напарник готов. Повторите действие":" • ждём согласия. F7 — отменить"));
        } catch(Exception e) { Warn(e); Reset(); }
    }
}
