using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using LiteNetLib.Utils;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

// Only the guest may request a new snapshot from the stock 13bit host.
// No new item, container or character data is accepted on this channel.
internal sealed class Drift
{
    int local,remote,consecutive;
    long seen;
    internal void Reset() { consecutive=0; seen=0; }
    internal bool Observe(int here,int there,bool idle,long now) {
        if(!idle || here==there) { Reset(); return false; }
        if(consecutive!=0 && now-seen<4000) return false;
        if(here!=local || there!=remote || now-seen>11500) consecutive=0;
        local=here; remote=there; seen=now;
        return ++consecutive>=3;
    }
}

// A status is a hint only. It cannot cast a vote, transfer gear or start a skip.
internal enum TaskHint : byte { Free, Menu, Trade, Pickup, Storage, Save, Loading, Reading, Sleep, Wait, Passing, Action }

internal static class Recovery
{
    internal static bool Enabled;
    const int Revision=0x01700000;
    static FieldInfo lights,snares,heaters,prefabs;
    static FieldInfo cookRefresh,cookFull;
    static Func<object,string> itemId,itemPrefab;
    static Func<object,float[]> position,rotation;
    static Func<GearItem,bool> loose;
    static Func<GearItem,bool,string> guid;
    static Func<string,string> basename;
    static int moved;
    static long verifyRejoin,historyAt;
    static bool combat=>Wildlife.Fighting;
    internal static bool Modern=>PartnerReady && (partnerInfo&unchecked((int)0xffff0000))==Revision;
    internal static int Partner=>peer;
    static long online;
    internal static bool CanWork=>Enabled && current!=null && current==session.GetValue(null) && online!=0 &&
        Environment.TickCount64-online<3600 && !watching && !manual && waitUntil==0 && !loading() && !saving() &&
        !quitting() && !waiting() && !resting() && !own() && !Exchange.Busy && Study.Requested==0 && !combat;
    internal static bool Controls=>Application.isFocused && !chat() && !dialog() && !Radio.MenuOpen && !uConsole.IsOn();
    internal static void ClockChanged() { nextCheckAt=Environment.TickCount64+300; nextFire=nextCheckAt+2000; }
    internal static int Room=>room;
    internal static void VerifyAfterJoin()=>verifyRejoin=Environment.TickCount64+180000;
    static int partnerInfo, ticket;
    static bool applied;
    const byte Pulse=0, Check=1, Request=2, Complete=3, Deferred=4;
    static FieldInfo session,world,area,items,containers,locks,open,placing,inspected,harvested,
        gearRequests,gearClaims,give,asking,release,nextState,nextClothes,nextCheck,nextWeather,nextTime,nextSky;
    static Func<bool> loading,busy,saving,quitting,resting,waiting,own,chat,dialog,inGame;
    static Func<List<int>> voters;
    static Action weather;
    static MethodInfo resync,linkOf,authority,fireTimes,writeTimes;
    static byte fireTag;
    static long nextFire;
    static int proof;
    static object current,instance;
    static int peer=-1,room,errors;
    static string scene;
    static long seen,nextPulse,nextCheckAt,nextScan,settle,until,allowed,waitUntil,requestAt,quietUntil,lastRemote,checkSince;
    static bool remoteIdle,manual,watching,autoUsed,autoPending;
    static readonly Drift drift=new();
    internal static bool Resyncing=>watching;
    internal static bool PartnerReady=>Fresh(peer);
    internal static bool Fresh(int id)=>Enabled && id>=0 && peer==id && !watching && seen!=0 &&
        lastRemote!=0 && Environment.TickCount64-lastRemote<3600 && current==session.GetValue(null);
    internal static void Install(Assembly mod) {
        if(!Link.Installed) throw new InvalidOperationException("Duo network missing");
        var n=mod.Network("CoopNetwork"); var w=mod.Network("World.WorldSync");
        var clock=mod.Network("TimeWeatherSync"); var rest=mod.Network("TogetherRest");
        var local=mod.Network("LocalPlayer"); var save=mod.Network("GameSave");
        var hold=mod.Network("World.GearHold");
        var gift=mod.GetType("TLDMultiplayer.Features.CoopRadial.GiveWindow",true);
        session=n.Field("s_Session"); world=w.Field("<Instance>k__BackingField"); area=w.Field("_scene");
        items=w.Field("_tracked"); containers=w.Field("_containerStates"); locks=w.Field("_locks");
        lights=w.Field("_lights"); snares=w.Field("_snares"); heaters=w.Field("_heaters"); prefabs=w.Field("_prefabs");
        var record=mod.Network("ItemRecord");
        var gi=record.Method("get_Guid"); var gp=record.Method("get_Prefab");
        var loc=record.Method("get_Position"); var rot=record.Method("get_Rotation");
        itemId=o=>(string)gi.Invoke(o,null); itemPrefab=o=>(string)gp.Invoke(o,null);
        position=o=>(float[])loc.Invoke(o,null); rotation=o=>(float[])rot.Invoke(o,null);
        loose=w.Method("IsWorldGear").CreateDelegate<Func<GearItem,bool>>();
        guid=w.Method("GearGuid").CreateDelegate<Func<GearItem,bool,string>>();
        basename=w.Method("GearPrefab").CreateDelegate<Func<string,string>>();
        open=w.Field("_openContainer"); placing=w.Field("_placing"); inspected=w.Field("_inspected");
        harvested=w.Field("_harvested"); gearRequests=hold.Field("s_Pending"); gearClaims=hold.Field("s_Claims");
        release=hold.Field("s_Release"); give=gift.Field("s_Open"); asking=gift.Field("s_Asking");
        nextState=n.Field("s_NextSendTime"); nextClothes=n.Field("s_NextOutfitResend"); nextCheck=n.Field("s_NextOutfitCheck");
        nextWeather=clock.Field("s_NextWeatherCheck"); nextTime=clock.Field("s_NextTimeSend");
        nextSky=w.Field("_nextScan");
        weather=clock.Method("ForceResend").CreateDelegate<Action>(); resync=w.Method("Resync");
        linkOf=w.Method("get_CurrentLink");
        authority=mod.Network("World.WorldLink").Method("get_Host");
        fireTimes=mod.Network("World.WorldHost").Method("FireTimesFor");
        writeTimes=mod.Network("World.FireTimesData").Method("Write");
        fireTag=Convert.ToByte(Enum.Parse(mod.Network("MessageType"),"FireTimes"));
        voters=n.Method("VotingPlayers").CreateDelegate<Func<List<int>>>();
        Func<bool> Flag(Type t,string name)=>t.Method(name).CreateDelegate<Func<bool>>();
        inGame=Flag(local,"InWorld"); loading=Flag(local,"SceneLoading"); busy=Flag(w,"GameBusy");
        saving=Flag(save,"SaveBusy"); quitting=Flag(save,"get_Quitting");
        resting=Flag(rest,"get_Shared"); waiting=Flag(rest,"get_WaitingForPartner");
        own=Flag(mod.Network("RestSync"),"get_OwnSkip");
        chat=Flag(mod.GetType("TLDMultiplayer.Features.Chat.ChatWindow",true),"get_KeysTaken");
        dialog=Flag(mod.Network("MultiplayerMenu"),"get_DialogOpen");
        var h=new HarmonyLib.Harmony("lan.duo.snapshot");
        var cooking=mod.Network("World.CookingSync");
        cookRefresh=cooking.Field("s_NextRefresh"); cookFull=cooking.Field("s_NextFullRefresh");
        h.Patch(cooking.Method("Progress"),transpiler:new HarmonyMethod(typeof(Recovery).Method(nameof(Cooking))));
        h.Patch(w.Method("OnSceneSnapshot"),
            prefix:new HarmonyMethod(typeof(Recovery).Method(nameof(BeforeSnapshot))),
            postfix:new HarmonyMethod(typeof(Recovery).Method(nameof(Applied))));
        h.Patch(w.Method("ApplySnapshotItem"),postfix:new HarmonyMethod(typeof(Recovery).Method(nameof(Align))));
        Enabled=true;
    }
    // Preserve the original reporting player, version checks and merge logic.
    static IEnumerable<CodeInstruction> Cooking(IEnumerable<CodeInstruction> instructions) {
        var code=instructions.ToList(); int hits=0;
        for(int i=2;i<code.Count;i++) {
            if(code[i].operand is FieldInfo f && f.Name=="NextReport" &&
               code[i].opcode==System.Reflection.Emit.OpCodes.Stfld &&
               code[i-1].opcode==System.Reflection.Emit.OpCodes.Add &&
               code[i-2].operand is float interval && interval==2f) {
                code[i-2].operand=.5f; hits++;
            }
        }
        if(hits!=1) throw new InvalidOperationException("13bit cooking timer changed");
        return code;
    }
    internal static bool ValidPose(float[] p,float[] q) {
        if(p==null || p.Length!=3 || q==null || q.Length!=4) return false;
        foreach(var v in p) if(!float.IsFinite(v) || Math.Abs(v)>100000) return false;
        float len=0; foreach(var v in q) len+=v*v;
        return len>.98f && len<1.02f;
    }
    static void Align(object __instance,object __0,Dictionary<string,GearItem> __1,HashSet<string> __2) {
        try {
            if(!Enabled || !Link.Active() || Link.Host() || __1==null || __instance!=world.GetValue(null)) return;
            string id=itemId(__0);
            if(string.IsNullOrEmpty(id) || !__1.TryGetValue(id,out var g) || g==null || __2?.Contains(id)==true ||
                g.m_InPlayerInventory || g.m_InsideContainer || g.m_MissionObject!=null || !g.gameObject.activeInHierarchy ||
                !loose(g) || guid(g,false)!=id || basename(g.gameObject.name)!=basename(itemPrefab(__0)) ||
                ((IDictionary)locks.GetValue(__instance)).Contains("gear:"+id) ||
                ((IDictionary)gearClaims.GetValue(null)).Contains("gear:"+id) || QuickPickup.Busy) return;
            var tracked=(Dictionary<string,Vector3>)items.GetValue(__instance);
            if(!tracked.ContainsKey(id)) return;
            var p=position(__0); var q=rotation(__0);
            if(!ValidPose(p,q)) return;
            var dest=new Vector3(p[0],p[1],p[2]);
            var facing=new Quaternion(q[0],q[1],q[2],q[3]);
            var tr=g.transform;
            if((dest-tr.position).sqrMagnitude<.0025f && Quaternion.Angle(tr.rotation,facing)<2f) return;
            tr.SetPositionAndRotation(dest,facing);
            tracked[id]=dest; moved++;
        } catch(Exception e) { if(++poseErrors<=2) MelonLogger.Warning("Duo item pose: "+e.Message); }
    }
    static int poseErrors;
    static void BeforeSnapshot(object __instance,string __0,out bool __state) {
        __state=watching && instance==__instance && scene==__0 && current==session.GetValue(null) && !Link.Ready();
    }
    static void Applied(object __instance,string __0,bool __state) {
        if(__state && watching && instance==__instance && scene==__0 && current==session.GetValue(null) && Link.Ready()) applied=true;
    }
    static void Reset() {
        current=instance=null; peer=-1; scene=null; room=0;
        online=nextFire=historyAt=0; proof=partnerInfo=ticket=moved=0; applied=false;
        seen=nextPulse=nextCheckAt=nextScan=settle=until=allowed=waitUntil=requestAt=quietUntil=lastRemote=checkSince=0;
        remoteIdle=manual=watching=autoPending=autoUsed=false; drift.Reset();
    }
    static void Note(string s)=>Link.Announce("LAN Duo • "+s,"LAN Duo • "+s);
    static bool Held(FieldInfo f)=>f.GetValue(instance) is UnityEngine.Object o && o!=null;
    static TaskHint Activity(out int hours) {
        hours=0;
        if(loading() || !inGame() || quitting()) return TaskHint.Loading;
        if(saving()) return TaskHint.Save;
        if(combat || JointWork.Busy) return TaskHint.Action;
        if(Exchange.Busy || (bool)give.GetValue(null) || (bool)asking.GetValue(null)) return TaskHint.Trade;
        if(resting() || own()) return TaskHint.Passing;
        if(Study.Requested>0) { hours=Study.Requested; return TaskHint.Reading; }
        if(waiting()) {
            hours=SharedRest.PendingHours(out bool sleepVote);
            if(hours==0) return TaskHint.Action;
            return sleepVote?TaskHint.Sleep:TaskHint.Wait;
        }
        if(QuickPickup.Busy || gearRequests.GetValue(null)!=null ||
           ((IDictionary)gearClaims.GetValue(null)).Count!=0 || ((IList)release.GetValue(null)).Count!=0 ||
           Held(placing) || Held(inspected) || Held(harvested)) return TaskHint.Pickup;
        if(!string.IsNullOrEmpty((string)open.GetValue(instance))) return TaskHint.Storage;
        if(Radio.MenuOpen || chat() || dialog() || busy() || InterfaceManager.IsOverlayActiveImmediate()) return TaskHint.Menu;
        if(((IDictionary)locks.GetValue(instance)).Count!=0) return TaskHint.Storage;
        var p=GameManager.GetPlayerManagerComponent();
        return p!=null && p.GetControlMode()==PlayerControlMode.Normal ? TaskHint.Free : TaskHint.Action;
    }
    static bool Idle()=>Activity(out _)==TaskHint.Free;
    internal static int Encode(int code,int hours)=>Revision | (Math.Clamp(hours,0,24)<<8) | (code&255);
    internal static string Describe(int info,bool details) {
        if(info==0 || (info>>16)==0x161) return details?"Обновите LAN Duo до 1.7.0":"";
        int n=(info>>8)&255;
        if((info&unchecked((int)0xffff0000))!=Revision || n>24 || (info&255)>(int)TaskHint.Action) return details?"Проверьте версию LAN Duo":"";
        var state=(TaskHint)(info&255);
        string suffix=n>0?$" • {n} ч":"";
        return state switch {
            TaskHint.Reading=>"Хочет читать"+suffix, TaskHint.Sleep=>"Хочет спать"+suffix,
            TaskHint.Wait=>"Хочет ждать вместе"+suffix, TaskHint.Passing=>"Идёт перемотка времени",
            TaskHint.Loading=>"Загрузка мира", TaskHint.Save=>"Сохранение игры",
            TaskHint.Trade=>"Обмен предметами", TaskHint.Pickup=>"Действие с предметом",
            TaskHint.Storage=>"Занят контейнер или предмет", TaskHint.Menu=>"Открыто меню",
            TaskHint.Action=>"Выполняется действие", _=>details?"Свободен":""
        };
    }
    internal static string Status(bool details,bool same) {
        if(!Enabled) return details?"Синхронизация недоступна":"";
        if(!same) return details?"F8 доступна в одной локации":"";
        long now=Environment.TickCount64;
        if(watching || manual || now<waitUntil) return "Обновление локации…";
        if(lastRemote==0) return details?"Ждём ответа LAN Duo":"";
        if(now-lastRemote>=3600) return "Нет новых данных от напарника";
        if(details) {
            long left=Math.Max(settle,allowed)-now;
            string timer=left>0?$"  •  F8 через {(left+999)/1000} с":"";
            return Describe(partnerInfo,true)+timer;
        }
        return Describe(partnerInfo,false);
    }
    static int Hash(string text) {
        unchecked {
            int h=17;
            if(text!=null) foreach(char c in text) h=(h^c)*16777619;
            return h;
        }
    }
    // Order-independent and independent of process-randomized string hashes.
    internal static int Fingerprint(IEnumerable<string> ids,IDictionary<string,string> boxes) {
        unchecked {
            int sum=0,x=0;
            foreach(string id in ids) { int h=Hash(id); sum+=h; x^=h; }
            foreach(var kv in boxes) { int h=Hash(kv.Key)*31+Hash(kv.Value); sum+=h; x^=h; }
            return sum*397^x;
        }
    }
    internal static int Part(string id,float x,float y,float z,string type,byte lamp,byte snare,byte heater) {
        unchecked {
            int h=Hash(id)*397^Hash(type);
            int Cell(float v)=>float.IsFinite(v)?(int)MathF.Round(v*4):int.MinValue;
            h=h*397^Cell(x); h=h*397^Cell(y); h=h*397^Cell(z);
            return (h*397)^(lamp<<16)^(snare<<8)^heater;
        }
    }
    static int Digest() {
        var map=(Dictionary<string,Vector3>)items.GetValue(instance);
        int h=Fingerprint(map.Keys,(Dictionary<string,string>)containers.GetValue(instance));
        if(!Modern) return h;
        var bulbs=(Dictionary<string,byte>)lights.GetValue(instance);
        var traps=(Dictionary<string,(byte,float)>)snares.GetValue(instance);
        var stoves=(Dictionary<string,(byte,float)>)heaters.GetValue(instance);
        var names=(Dictionary<string,string>)prefabs.GetValue(instance);
        foreach(var (key,v) in map) {
            bulbs.TryGetValue(key,out byte light); traps.TryGetValue(key,out var trap);
            stoves.TryGetValue(key,out var stove); names.TryGetValue(key,out string type);
            h=unchecked(h+Part(key,v.x,v.y,v.z,type,light,trap.Item1,stove.Item1));
        }
        return h;
    }
    static void Send(byte op,bool idle=false,int value=0) {
        Link.Send(peer,Link.Refresh,w=>{w.Put((byte)1); w.Put(op); w.Put(room); w.Put(idle?(byte)1:(byte)0); w.Put(value);});
    }
    // Ask the original host ledger for this guest's remaining fuel. A
    // host-side local timer would give wrong results after personal actions.
    static void FireUpdate(object link,string areaName,int target) {
        if(link==null || !Link.Host()) return;
        var host=authority.Invoke(link,null);
        if(host==null) return;
        var data=fireTimes.Invoke(host,new object[]{areaName,target});
        Link.Send(target,fireTag,writeTimes.CreateDelegate<Action<NetDataWriter>>(data));
    }
    static void Nudge() {
        nextState.SetValue(null,0f); nextClothes.SetValue(null,0f); nextCheck.SetValue(null,0f);
        nextSky.SetValue(instance,0f);
        cookRefresh.SetValue(null,0f); cookFull.SetValue(null,0f);
        if(Link.Host()) { nextTime.SetValue(null,0f); nextWeather.SetValue(null,0f); weather(); }
        Wildlife.Refresh(scene);
    }
    internal static bool Valid(int size,int version,int op,int flag,bool host) =>
        size==11 && version==1 && flag is 0 or 1 && (op==Pulse || op==Request || op==Deferred ||
            (host?op==Complete:op==Check));
    // Host requests are negative. Guest requests are positive and must
    // come back with the original number. 1.6.0 sends zero in this field.
    internal static bool RequestOK(bool host,int id,int expected,bool pending,bool legacy) =>
        id==0 ? legacy : host ? id>0 : id<0 || (pending && expected==id);
    internal static bool AckOK(int id,int expected,long deadline,long now)=>deadline>now && id==expected;
    internal static void Receive(int id,NetDataReader r) {
        if(id!=peer || peer<0 || current!=session.GetValue(null) || instance!=world.GetValue(null) ||
            r.AvailableBytes!=11 || watching) return;
        int version=r.GetByte(),op=r.GetByte(),from=r.GetInt(),idle=r.GetByte(),digest=r.GetInt();
        bool host=Link.Host();
        if(!Valid(11,version,op,idle,host)) return;
        long now=Environment.TickCount64;
        if(op==Pulse) online=(digest&unchecked((int)0xffff0000))==Revision?now:0;
        if(from!=room || (string)area.GetValue(instance)!=scene) {
            if(op!=Pulse) return; // Only a heartbeat can report that the peer changed areas.
            remoteIdle=manual=autoPending=false; drift.Reset(); waitUntil=checkSince=lastRemote=seen=0; ticket=partnerInfo=0; return;
        }
        bool returned=seen==0 || now-seen>4000;
        seen=now;
        if(returned) { nextCheckAt=now+500; nextFire=now+6500; historyAt=now+3000; drift.Reset(); }
        if(op==Pulse) {
            remoteIdle=idle==1;
            partnerInfo=digest;
            lastRemote=now;
            if(!remoteIdle) { drift.Reset(); autoPending=false; }
            return;
        }
        if(op==Check) {
            if(now<settle || now<allowed || autoUsed || now-lastRemote>3000 || !remoteIdle || idle!=1 || now<quietUntil) return;
            if(checkSince!=0 && now-checkSince<4000) return;
            checkSince=now;
            if(!Idle()) { drift.Reset(); return; }
            int local=Digest();
            autoPending=drift.Observe(local,digest,true,now);
            if(autoPending) proof=local;
            return;
        }
        if(op==Complete || op==Deferred) {
            if(op==Complete && digest==0) nextFire=now+2500;
            if(!AckOK(digest,ticket,waitUntil,now)) return;
            if(op==Complete) { nextFire=now+2500; allowed=now+30000; }
            Note(op==Complete?"Напарник обновил локацию":"Синхронизация отложена. Проверьте панель напарника");
            ticket=0; waitUntil=0; return;
        }
        if(!RequestOK(host,digest,ticket,waitUntil>now,partnerInfo==0)) return;
        if(now<requestAt || manual || (host && waitUntil>now)) return;
        requestAt=now+8000;
        if(!Idle() || now<allowed || now<settle || !Fresh(id) || !Link.SameScene(id)) { Send(Deferred,false,digest); return; }
        Nudge();
        ticket=digest;
        if(host) { Send(Request,true,ticket); allowed=now+15000; waitUntil=now+24000; }
        else { manual=true; until=now+3500; waitUntil=0; }
    }
    static void RequestFromKey(long now) {
        if(!PartnerReady || now-lastRemote>3200 || !Link.SameScene(peer)) { Note("Дождитесь напарника в одной локации и проверьте связь"); return; }
        if(manual || waitUntil>now) { Note("Обновление уже запрошено"); return; }
        long left=Math.Max(settle,allowed)-now;
        if(left>0) { Note($"Повторите F8 через {(left+999)/1000} с"); return; }
        var activity=Activity(out int hours);
        if(activity!=TaskHint.Free) { Note("У вас • "+Describe(Encode((int)activity,hours),false)); return; }
        if(!remoteIdle) {
            string why=Describe(partnerInfo,false);
            Note("У напарника • "+(why.Length==0?"Идёт действие":why)); return;
        }
        Nudge();
        ticket=partnerInfo==0?0:System.Random.Shared.Next(1,int.MaxValue)*(Link.Host()?-1:1);
        Send(Request,true,ticket); waitUntil=now+24000;
        if(Link.Host()) allowed=now+15000;
        Note("Запрошено обновление локации у гостя");
    }
    static void Start(long now) {
        if(Link.Host() || watching || !(manual || autoPending)) return;
        bool ready=now>=settle && now>=allowed && now>=quietUntil && remoteIdle && now-lastRemote<2700 &&
            Link.Connected() && Link.SameScene(peer) && Idle();
        if(!ready || (manual && now>until)) {
            if(manual && now>until) { Send(Deferred,false,ticket); Note("Локация занята. Повторите F8 позже"); manual=false; ticket=0; waitUntil=0; }
            autoPending=false; return;
        }
        if(!manual) {
            if(waitUntil>now || Digest()!=proof) { autoPending=false; drift.Reset(); return; }
            if(verifyRejoin>now) verifyRejoin=0;
            else autoUsed=true;
            ticket=0;
        }
        manual=autoPending=applied=false; watching=true; moved=0; until=now+20000;
        allowed=now+30000; drift.Reset(); waitUntil=0;
        MelonLogger.Msg("Duo resync: requesting 13bit host snapshot for "+scene);
        Note("Обновляем локацию с хоста…");
        try { resync.Invoke(instance,null); }
        catch { watching=false; Send(Deferred,false,ticket); ticket=0; throw; }
    }
    internal static void Tick() {
        try {
            if(!Link.Active() || Link.Others()!=1 || Link.Unreachable()) { if(current!=null) Reset(); return; }
            long now=Environment.TickCount64;
            object s=session.GetValue(null),w=world.GetValue(null);
            if(w==null) { Reset(); return; }
            string a=(string)area.GetValue(w);
            if(s!=current || instance!=w || scene!=a) Reset();
            if(watching && (!Link.Ready() || !applied)) {
                if(now>until) { watching=false; Send(Deferred,false,ticket); ticket=0; Note("Нет подтверждения загрузки. Дождитесь локации перед подбором вещей"); }
                return;
            }
            if(!Link.Ready() || string.IsNullOrEmpty(a)) return;
            if(current==null) {
                var ids=voters(); if(ids.Count!=2) return;
                current=s; instance=w; scene=a; peer=ids[1]; room=Speech.SceneId(a);
                settle=now+6000; nextCheckAt=now+1200; quietUntil=now+1200;
            }
            if(watching) {
                watching=false; settle=now+6000;
                Nudge(); Send(Complete,false,ticket); ticket=0; Note("Снимок локации получен");
                MelonLogger.Msg("Duo resync: scene ready "+scene+", aligned "+moved);
            }
            if(now>=nextCheckAt && !loading() && !resting() && !own() && !JointWork.Busy && !combat && !Exchange.Busy) {
                Nudge(); nextCheckAt=long.MaxValue;
            }
            if(now>=nextPulse) {
                var ids=voters();
                if(ids.Count!=2 || ids[1]!=peer) { Reset(); return; }
                var activity=Activity(out int hours);
                bool idle=activity==TaskHint.Free;
                if(!idle) { quietUntil=now+1800; drift.Reset(); autoPending=false; }
                Send(Pulse,idle,Encode((int)activity,hours));
                if(Modern && now>=historyAt && historyAt>0 && !combat) {
                    historyAt=0; Wildlife.Replay(peer,room);
                }
                if(verifyRejoin!=0 && now>=settle && now>=quietUntil && idle && remoteIdle && Modern &&
                    !Link.Host() && Link.SameScene(peer) && !manual && waitUntil==0 && now>=allowed) {
                    if(now<verifyRejoin) { proof=Digest(); autoPending=true; }
                    else verifyRejoin=0;
                }
                if(Link.Host() && now>=nextScan && now>=settle && idle && now>=quietUntil && remoteIdle &&
                   Fresh(peer) && Link.SameScene(peer)) {
                    Send(Check,true,Digest()); nextScan=now+5000;
                    if(now>=nextFire) {
                        nextFire=now+15000;
                        FireUpdate(linkOf.Invoke(null,null),scene,peer);
                        nextTime.SetValue(null,0f); nextWeather.SetValue(null,0f); weather();
                    }
                }
                nextPulse=now+1000;
            }
            if(waitUntil>0 && now>=waitUntil) { waitUntil=0; ticket=0; Note("Нет подтверждения обновления локации"); }
            if(Application.isFocused && Input.GetKeyDown(KeyCode.F8) && !Radio.MenuOpen && !chat() && !dialog() && !uConsole.IsOn())
                RequestFromKey(now);
            Start(now);
        } catch(Exception e) {
            if(++errors<=4) MelonLogger.Warning("Duo recovery: "+e);
            if(errors>=8) { Reset(); Enabled=false; }
        }
    }
}
