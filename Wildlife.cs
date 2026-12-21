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

// Control messages use the existing session and reliable ordered channel.
// Speech is independent, with no retransmissions or delays to GearHold.
// No second socket, new port, or additional save data.
internal static class Link
{
    internal const byte Impact = 210, Trade = 211, Voice = 212, Marker = 213, Hello = 214, Reading = 215;
    internal const byte RestHello = 216;
    internal const byte Refresh = 217, Trail=218, Work=219, Basket=220, Tracks=221, Party=222;
    internal static Func<bool> Active, Host, Unreachable, Ready;
    internal static Func<int> Others;
    internal static Func<int,bool> SameScene;
    internal static Action<string,string> Announce;
    internal static bool Installed;
    static MethodInfo toHost, toGuest, fast;
    static object voiceTag;
    static Type tag;
    internal static void Install(Assembly mod)
    {
        var net = mod.Network("CoopNetwork");
        tag = mod.Network("MessageType");
        for(int n=Impact;n<=Party;n++) if(Enum.IsDefined(tag,(byte)n)) throw new InvalidOperationException();
        fast=net.Method("SendUnreliable");
        voiceTag=Enum.ToObject(tag,Voice);
        toHost = net.Method("SendToHost");
        toGuest = net.Method("SendTo");
        Host = net.Method("get_IsHost").CreateDelegate<Func<bool>>();
        Active = net.Method("get_InSession").CreateDelegate<Func<bool>>();
        Unreachable = net.Method("get_HostUnreachable").CreateDelegate<Func<bool>>();
        Ready = mod.Network("World.WorldSync").Method("get_SceneSynced").CreateDelegate<Func<bool>>();
        Others = net.Method("get_OtherPlayerCount").CreateDelegate<Func<int>>();
        SameScene = mod.Network("PartnerBlasts").Method("SameScene").CreateDelegate<Func<int,bool>>();
        Announce = AccessTools.Method(net,"Announce",new[]{typeof(string),typeof(string)}).CreateDelegate<Action<string,string>>();
        new HarmonyLib.Harmony("lan.duo.link").Patch(net.Method("OnMessage"),
            prefix:new HarmonyMethod(typeof(Link).Method(nameof(Receive))));
        Installed = true;
    }
    internal static bool Connected() => Installed && Active() && Others()==1 && !Unreachable() && Ready();
    internal static bool Group() => Installed && Active() && Others()>1;
    internal static void Audio(Action<NetDataWriter> write) => fast.Invoke(null,new object[]{voiceTag,write,-1});
    internal static void Send(int peer, byte type, Action<NetDataWriter> write)
    {
        var id = Enum.ToObject(tag,type);
        if (Host()) toGuest.Invoke(null,new object[]{peer,id,write});
        else toHost.Invoke(null,new object[]{id,write});
    }
    static bool Receive(int __0, object __1, NetDataReader __2)
    {
        byte type = Convert.ToByte(__1);
        if (type<Impact || type>Party) return true;
        try {
            if(type==Marker) return false;
            if(type==Party) { GroupExtras.Receive(__0,__2); return false; }
            if (!Connected() || (__0 > 0) != Host() || __0 < 0 || __2.AvailableBytes > (type==Basket?60000:2048)) return false;
            if(type==Basket) { if(Exchange.Enabled) Exchange.Parcel(__0,__2); return false; }
            if(type==Work) { if(JointWork.Enabled) JointWork.Receive(__0,__2); return false; }
            if(type==Tracks) { if(Wildlife.Tracks) Wildlife.History(__0,__2); return false; }
            if (type == Trade && Exchange.Enabled) Exchange.Receive(__0, TradeFrame.Read(__2));
            else if (type == Impact && Wildlife.Enabled) Wildlife.Receive(__0,__2);
            else if (type==Reading) { if(Study.Enabled) Study.Receive(__0,__2); }
            else if (type==RestHello) { if(SharedRest.Enabled) SharedRest.Receive(__0,__2); }
            else if (type==Refresh) { if(Recovery.Enabled) Recovery.Receive(__0,__2); }
            else if (type==Trail) { if(Wildlife.Tracks) Wildlife.Drop(__0,__2); }
            else if (type>=Voice && Radio.Enabled) Radio.Receive(__0,type,__2);
        } catch (Exception ex) { MelonLogger.Warning("Duo message ignored: " + ex.Message); }
        return false;
    }
}

internal static class Wildlife
{
    internal static bool Enabled;
    static FieldInfo nextStates, nextRoster, nextBorrowed, own, ai, scene;
    static FieldInfo item, kind, x, y, z, shooter, last, has, lastAt, peak, jitter, used;
    static Func<bool> leads;
    static Func<int,bool> dying;
    static Func<BaseAi,bool> skipped;
    static Func<List<int>> copies;
    static Func<int,GameObject> root;
    static FieldInfo copyId, copyMode, inHands, held;
    static Action<string,List<int>> want;
    static Action carcasses;
    static FieldInfo lastMode,nextOwner,nextRegions,takeover,leaving,claims,claimMap,loans,borrowed,resendUntil;
    static readonly Dictionary<int,float> requested=new();
    static float fastUntil, lastBurst = -10, lastReport = -10;
    static string current;
    static readonly List<Landing> queue = new();
    static readonly Dictionary<int,float> recent = new();
    static int errors;
    static long fightUntil,reliableAt,historyReceived;
    internal static bool Fighting=>Environment.TickCount64<fightUntil;
    static readonly Queue<(int room,long at,byte[] packet)> blood=new();
    static readonly Dictionary<int,long> shown=new();
    readonly record struct Landing(string Scene, Vector3 At, float Time, int Animal);
    static void Warn(Exception e)
    {
        if (++errors <= 4) MelonLogger.Warning("Duo wildlife: " + e);
    }
    internal static void Install(Assembly mod)
    {
        var net=mod.Network("Animals.AnimalNet");
        var clock=mod.Network("Animals.AnimalClock");
        var puppets=mod.Network("Animals.AnimalPuppets");
        var shot=mod.Network("ShotData");
        nextStates=net.Field("s_NextStates"); nextRoster=net.Field("s_NextRoster");
        nextOwner=net.Field("s_NextOwner"); nextRegions=net.Field("s_NextRegions");
        takeover=net.Field("s_TakeOver"); leaving=net.Field("s_Leaving");
        claims=net.Field("s_Claims"); loans=net.Field("s_Lent"); borrowed=net.Field("s_Borrowed");
        claimMap=claims.FieldType.Field("_claims");
        carcasses=net.Method("ResendCarcasses").CreateDelegate<Action>();
        nextBorrowed=net.Field("s_NextBorrowedStates");
        own=net.Field("s_OwnIds"); ai=net.GetNestedType("Own",BindingFlags.Public|BindingFlags.NonPublic).Field("Ai");
        lastMode=ai.DeclaringType.Field("LastMode");
        resendUntil=ai.DeclaringType.Field("ResendUntil");
        scene=net.Field("s_Scene");
        ownerOf=net.Method("OwnerOf");
        leads=net.Method("LeadsHere").CreateDelegate<Func<bool>>();
        dying=net.Method("DeathPending").CreateDelegate<Func<int,bool>>();
        skipped=net.Method("Skipped").CreateDelegate<Func<BaseAi,bool>>();
        copies=puppets.Method("get_Ids").CreateDelegate<Func<List<int>>>();
        root=puppets.Method("RootOf").CreateDelegate<Func<int,GameObject>>();
        var copy=puppets.GetNestedType("Copy",BindingFlags.Public|BindingFlags.NonPublic);
        copyId=copy.Field("Id"); copyMode=copy.Field("Mode");
        inHands=copy.Field("InHands"); held=copy.Field("Hold");
        want=net.Method("SendWant").CreateDelegate<Action<string,List<int>>>();
        item=shot.Field("Item"); kind=shot.Field("Kind"); shooter=shot.Field("Shooter");
        x=shot.Field("X"); y=shot.Field("Y"); z=shot.Field("Z");
        last=clock.Field("_last"); has=clock.Field("_has"); lastAt=clock.Field("_lastAt");
        peak=clock.Field("_peak"); jitter=clock.Field("<Jitter>k__BackingField"); used=clock.Field("_used");
        var h=new HarmonyLib.Harmony("lan.duo.wildlife");
        void Patch(Type t,string name,string method,bool before=false) {
            var hook=new HarmonyMethod(typeof(Wildlife).Method(method));
            if (before) h.Patch(t.Method(name),prefix:hook);
            else h.Patch(t.Method(name),postfix:hook);
        }
        try {
            Patch(net,"Lead",nameof(BeforeLead),true);
            Patch(net,"NoteMode",nameof(Changing),true);
            Patch(net,"ApplyHit",nameof(HandedBack));
            Patch(net,"ApplyNearMiss",nameof(HandedBack));
            Patch(net,"OwnerChanged",nameof(OwnerChanged));
            Patch(puppets,"WatchData",nameof(Recover));
            Patch(net,"SendStates",nameof(AfterStates));
            Patch(net,"UpdateBorrowed",nameof(Borrowed));
            Patch(net,"NoteStoneMiss",nameof(Miss));
            Patch(net,"Reset",nameof(SessionReset));
            Patch(net,"TakeBack",nameof(HandedBack));
            foreach(string method in new[]{"SendPassingAttack","HandleAction","SendBite","ApplyBite","LendForStruggle","StartStruggle","HandleLend","TakeBack"})
                Patch(net,method,nameof(Combat));
            Patch(mod.Network("CoopNetwork"),"SendAnimal",nameof(Priority),true);
            Patch(mod.Network("PartnerBlasts"),"OnLanded",nameof(Remote));
            Patch(mod.Network("CoopNetwork"),"SendShot",nameof(Local));
            Patch(clock,"Sample",nameof(ClockSample),true);
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }
    static void SessionReset() {
        fightUntil=reliableAt=historyReceived=0; blood.Clear(); shown.Clear();
        Reset();
    }
    static void Reset()
    {
        queue.Clear(); recent.Clear(); requested.Clear(); current=null; fastUntil=0; lastBurst=lastReport=-10;
    }
    static void Recover(object __0,float __1)
    {
        if (__1<(Fighting?.48f:1.25f)) return;
        try {
            if ((byte)copyMode.GetValue(__0)==(byte)AiMode.Dead || (bool)inHands.GetValue(__0) ||
                held.GetValue(__0)!=null) return;
            int id=(int)copyId.GetValue(__0);
            float now=Time.unscaledTime;
            if (requested.TryGetValue(id,out float lastAsk) && now-lastAsk<(Fighting?1f:3f)) return;
            if (requested.Count>512) requested.Clear();
            requested[id]=now;
            if (!Link.Connected() || leads()) return;
            var area=(string)scene.GetValue(null);
            if (string.IsNullOrEmpty(area)) return;
            int owner=(int)ownerOf.Invoke(null,new object[]{area});
            if (owner>=0 && Link.SameScene(owner)) want(area,new List<int>{id});
        } catch(Exception e) { Warn(e); }
    }
    // A stunned animal may be lent to the same peer minutes apart. Its old
    // jitter estimate and sender offset must not carry into the next stream.
    static bool ClockSample(object __instance,float __0,float __1)
    {
        if (!float.IsFinite(__0) || !float.IsFinite(__1)) return false;
        if (!(bool)has.GetValue(__instance)) return true;
        if (__1-(float)lastAt.GetValue(__instance)>1.25f) {
            has.SetValue(__instance,false); last.SetValue(__instance,float.MinValue);
            peak.SetValue(__instance,0f); jitter.SetValue(__instance,0f); used.SetValue(__instance,-1f);
            return true;
        }
        // Chunks captured at the same time still reach their separate tracks.
        return __0>(float)last.GetValue(__instance);
    }
    static void Local(object __0) => Land(__0,false);
    static void Remote(object __0) => Land(__0,true);
    static void Land(object shot,bool remote)
    {
        try {
            if (Convert.ToInt32(kind.GetValue(shot))!=14 || (string)item.GetValue(shot)!="GEAR_Stone" ||
                !Link.Connected() || !leads() || (remote && !Link.SameScene((int)shooter.GetValue(shot)))) return;
            Enqueue(new Vector3((float)x.GetValue(shot),(float)y.GetValue(shot),(float)z.GetValue(shot)),0);
        } catch(Exception e) { Warn(e); }
    }
    static void Enqueue(Vector3 point,int id)
    {
        if (!float.IsFinite(point.x) || !float.IsFinite(point.y) || !float.IsFinite(point.z) || queue.Count>=16) return;
        float now=Time.unscaledTime;
        string area=(string)scene.GetValue(null);
        if (current!=area) { Reset(); current=area; }
        foreach(var q in queue)
            if (q.Animal==id && now-q.Time<.15f && (q.At-point).sqrMagnitude<.16f) return;
        queue.Add(new Landing(area,point,now,id));
        Burst(now);
    }
    static void Burst(float now)
    {
        fastUntil=now+2f;
        if (now-lastBurst<.35f) return;
        lastBurst=now;
        nextStates.SetValue(null,0f);
        nextRoster.SetValue(null,0f);
    }
    static void HandedBack()
    {
        try { if (Link.Connected()) Burst(Time.unscaledTime); } catch(Exception e) { Warn(e); }
    }
    static void Combat() {
        if(!Link.Connected()) return;
        fightUntil=Environment.TickCount64+3200;
        nextBorrowed.SetValue(null,0f); nextStates.SetValue(null,0f);
    }
    internal static bool Reliable(int type,long now,long until,long next) =>
        type==59 || type==48 || type==49 || (type==42 && now<until && now>=next);
    static void Priority(object __0,ref LiteNetLib.DeliveryMethod __2) {
        int type=Convert.ToInt32(__0);
        long now=Environment.TickCount64;
        if(!Reliable(type,now,fightUntil,reliableAt)) return;
        if(type==42) reliableAt=now+400;
        __2=LiteNetLib.DeliveryMethod.ReliableOrdered;
    }
    static void Changing(object __0,BaseAi __1) {
        try {
            if(__1!=null && Convert.ToInt32(lastMode.GetValue(__0))!=(int)__1.m_CurrentMode && Link.Connected()) {
                if(__1.m_CurrentMode is AiMode.Attack or AiMode.Struggle or AiMode.PassingAttack) Combat();
                Burst(Time.unscaledTime);
            }
        } catch(Exception e) { Warn(e); }
    }
    static void OwnerChanged(string __0) {
        if(__0!=(string)scene.GetValue(null)) return;
        Reset();
        current=(string)scene.GetValue(null);
        HandedBack();
    }
    internal static void Refresh(string location) {
        if(!Enabled || !Link.Connected() || location!=(string)scene.GetValue(null)) return;
        try {
            float now=Time.unscaledTime;
            Burst(now);
            if(Link.Host()) nextOwner.SetValue(null,0f);
            if(!leads() || (bool)takeover.GetValue(null) || (bool)leaving.GetValue(null)) return;
            nextRoster.SetValue(null,0f);
            nextRegions.SetValue(null,0f);
            if(((IDictionary)claimMap.GetValue(claims.GetValue(null))).Count==0 && ((IDictionary)loans.GetValue(null)).Count==0 &&
               ((IDictionary)borrowed.GetValue(null)).Count==0) {
                carcasses();
                foreach(object a in ((IDictionary)own.GetValue(null)).Values)
                    resendUntil.SetValue(a,Math.Max((float)resendUntil.GetValue(a),now+1.25f));
            }
        } catch(Exception e) { Warn(e); }
    }
    // Replicate new ordinary blood drops only. Keep all decal rendering
    // in the game's own manager and never create an AI for a puppet.
    internal static bool Tracks;
    static bool drawing;
    static long sentAt,receivedAt;
    static Func<List<int>> participants;
    internal static void InstallTracks(Assembly mod) {
        if(!Enabled || !Link.Installed) return;
        participants=mod.Network("CoopNetwork").Method("VotingPlayers").CreateDelegate<Func<List<int>>>();
        new HarmonyLib.Harmony("lan.duo.tracks").Patch(typeof(DynamicDecalsManager).Method("AddDynamicDecalProjector"),
            postfix:new HarmonyMethod(typeof(Wildlife).Method(nameof(Track))));
        Tracks=true;
    }
    static void Track(DecalProjectorInstance __0) {
        try {
            if(drawing || __0==null || __0.m_DecalProjectorType!=DecalProjectorType.AnimalBlood ||
               !Link.Active() || !Link.Ready() || !leads() || Recovery.Resyncing || Environment.TickCount64-sentAt<65) return;
            var ids=participants();
            string area=(string)scene.GetValue(null);
            if(string.IsNullOrEmpty(area)) return;
            Vector3 p=__0.m_Pos,n=__0.m_Normal,s=__0.m_Scale;
            int id=0; float best=36;
            foreach(DictionaryEntry entry in (IDictionary)own.GetValue(null)) {
                var animal=(BaseAi)ai.GetValue(entry.Value);
                if(animal==null || !animal.gameObject.activeInHierarchy) continue;
                float d=(animal.transform.position-p).sqrMagnitude;
                if(d<best) { best=d; id=(int)entry.Key; }
            }
            if(id==0) return;
            sentAt=Environment.TickCount64;
            void Write(NetDataWriter w) {
                w.Put((byte)1); w.Put(Speech.SceneId(area)); w.Put(id);
                w.Put(p.x); w.Put(p.y); w.Put(p.z); w.Put(n.x); w.Put(n.y); w.Put(n.z);
                w.Put(s.x); w.Put(s.y); w.Put(s.z); w.Put(__0.m_Yaw);
                w.Put(__0.m_CreateUVRectangleIndex); w.Put(__0.m_Indoors?(byte)1:(byte)0);
            }
            var buf=new NetDataWriter(); Write(buf);
            blood.Enqueue((Speech.SceneId(area),sentAt,buf.CopyData()));
            while(blood.Count>32) blood.Dequeue();
            if(ids.Count==2 && Link.Connected() && Link.SameScene(ids[1])) Link.Send(ids[1],Link.Trail,Write);
        } catch(Exception e) { Warn(e); }
    }
    internal static bool SafeDrop(float distance,float normal,float scale,float angle,int uv,int count,int inside) =>
        distance>=0 && distance<=900 && normal>=.6f && normal<=1.4f && scale>0 && scale<=36 &&
        Math.Abs(angle)<=3600 && uv>=0 && uv<count && inside is 0 or 1;
    internal static bool Recent(int room,int expected,long age)=>room==expected && age>=0 && age<=300000;
    internal static void Replay(int peer,int room) {
        if(!Tracks || !leads() || !Link.SameScene(peer)) return;
        long now=Environment.TickCount64;
        var list=blood.Where(b=>Recent(b.room,room,now-b.at)).ToList();
        if(list.Count>0) Link.Send(peer,Link.Tracks,w=>{
            w.Put((byte)list.Count); foreach(var b in list) w.Put(b.packet);
        });
    }
    internal static void History(int peer,NetDataReader r) {
        if(!Recovery.Modern || r.AvailableBytes<55 || Environment.TickCount64-historyReceived<10000) return;
        int count=r.GetByte();
        if(count is <1 or >32 || r.AvailableBytes!=54*count) return;
        historyReceived=Environment.TickCount64;
        for(int i=0;i<count;i++) {
            byte[] data=new byte[54]; r.GetBytes(data,54);
            Render(peer,new NetDataReader(data),true);
        }
    }
    internal static void Drop(int peer,NetDataReader r)=>Render(peer,r,false);
    static void Render(int peer,NetDataReader r,bool historic) {
        if(r.AvailableBytes!=54 || r.GetByte()!=1 || leads() || !Link.SameScene(peer) || Recovery.Resyncing ||
           (!historic && Environment.TickCount64-receivedAt<50)) return;
        string area=(string)scene.GetValue(null);
        if(string.IsNullOrEmpty(area) || r.GetInt()!=Speech.SceneId(area) || (int)ownerOf.Invoke(null,new object[]{area})!=peer) return;
        int id=r.GetInt();
        if(id==0 || !copies().Contains(id)) return;
        var go=root(id);
        if(go==null || !go.activeInHierarchy) return;
        Vector3 Read()=>new Vector3(r.GetFloat(),r.GetFloat(),r.GetFloat());
        var p=Read(); var n=Read(); var s=Read();
        float angle=r.GetFloat(); int uv=r.GetInt(),inside=r.GetByte();
        var mgr=GameManager.GetDynamicDecalsManager();
        float sq=(go.transform.position-p).sqrMagnitude;
        if(mgr==null || mgr.m_DynamicDecalProjectors==null || mgr.m_AtlasUvInfo?.m_Uvs==null ||
           !SafeDrop(historic?sq/100:sq,n.sqrMagnitude,s.sqrMagnitude,angle,uv,mgr.m_AtlasUvInfo.m_Uvs.Length,inside)) return;
        int key=HashCode.Combine(area,id,p.x,p.y,p.z,uv);
        if(shown.TryGetValue(key,out long then) && Environment.TickCount64-then<=300000) return;
        if(shown.Count>=512) shown.Remove(shown.Keys.First());
        receivedAt=Environment.TickCount64;
        try {
            drawing=true;
            var d=mgr.CreateDecal(p,angle,n,uv,s,DecalProjectorType.AnimalBlood,inside==1);
            if(d!=null && !mgr.m_DynamicDecalProjectors.Contains(d)) mgr.AddDynamicDecalProjector(d);
            if(d!=null) shown[key]=receivedAt;
        } finally { drawing=false; }
    }
    // 13bit's NoteStoneMiss only logs a ground hit beside a puppet. Report
    // the nearest network ID even when no native thrown-item event followed.
    static void Miss(Vector3 __1)
    {
        try {
            if (!Link.Connected() || leads()) return;
            float now=Time.unscaledTime;
            if (now-lastReport<.2f) return;
            int id=0; float nearest=16;
            foreach(int n in copies()) {
                var go=root(n);
                if (go==null || !go.activeInHierarchy) continue;
                float d=(go.transform.position-__1).sqrMagnitude;
                if (d<nearest) { nearest=d; id=n; }
            }
            if (id==0) return;
            string area=(string)scene.GetValue(null);
            if (string.IsNullOrEmpty(area)) return;
            int owner=(int)ownerOf.Invoke(null,new object[]{area});
            if (owner<0 || !Link.SameScene(owner)) return;
            lastReport=now;
            Link.Send(owner,Link.Impact,w=>{
                w.Put(area,128); w.Put(id); w.Put(__1.x); w.Put(__1.y); w.Put(__1.z);
            });
        } catch(Exception e) { Warn(e); }
    }
    static MethodInfo ownerOf;
    internal static void Receive(int sender,NetDataReader r)
    {
        if (!leads() || !Link.SameScene(sender) || r.GetString(128)!=(string)scene.GetValue(null) ||
            r.AvailableBytes!=16) return;
        int id=r.GetInt();
        if (id==0 || !((IDictionary)own.GetValue(null)).Contains(id)) return;
        Enqueue(new Vector3(r.GetFloat(),r.GetFloat(),r.GetFloat()),id);
    }
    static void BeforeLead(string __0,float __1)
    {
        try {
            if (current!=__0) { Reset(); current=__0; }
            if (queue.Count==0) return;
            if (!Link.Connected() || !leads()) { queue.Clear(); return; }
            for (int i=queue.Count-1;i>=0;i--) {
                var impact=queue[i];
                if (__1-impact.Time<.10f) continue; // let the normal stun/handoff resolve first
                queue.RemoveAt(i);
                if (impact.Scene!=__0 || __1-impact.Time>.85f) continue;
                foreach(DictionaryEntry entry in (IDictionary)own.GetValue(null)) {
                    int id=(int)entry.Key;
                    if (impact.Animal!=0 && impact.Animal!=id) continue;
                    if (recent.TryGetValue(id,out float then) && __1-then<1f) continue;
                    var animal=(BaseAi)ai.GetValue(entry.Value);
                    if (animal==null || skipped(animal) || !animal.gameObject.activeInHierarchy) continue;
                    float d=(animal.transform.position-impact.At).sqrMagnitude;
                    if (!(d<=25f) || dying(id)) continue;
                    var mode=animal.m_CurrentMode;
                    if (!ShouldFlee((int)animal.m_AiSubType,(int)mode,d,animal.m_FleeFromStoneBounceDistance)) continue;
                    recent[id]=__1;
                    animal.SetFleeReason(BaseAi.AiFleeReason.ThrownStone);
                    animal.FleeFrom(impact.At);
                    MelonLogger.Msg($"Duo wildlife: {__0} #{id} stone at {MathF.Sqrt(d):F1} m, {mode} -> {animal.m_CurrentMode}");
                }
            }
            if (recent.Count>256) recent.Clear();
        } catch(Exception e) { Warn(e); }
    }
    // Never override predator AI, a struggle, a stun, or a scripted sequence.
    internal static bool ShouldFlee(int species,int mode,float distanceSquared,int bounceRange)
    {
        if (species!=(int)AiSubType.Rabbit && species!=(int)AiSubType.Stag) return false;
        if ((AiMode)mode is not (AiMode.Wander or AiMode.WanderPaused or AiMode.Idle or
            AiMode.Investigate or AiMode.Feeding or AiMode.ScratchingAntlers)) return false;
        float radius=Math.Clamp(bounceRange,2,5);
        return distanceSquared>=0 && distanceSquared<=radius*radius;
    }
    static void AfterStates(float __1)
    {
        // The existing encoder still handles chunking, animation, HP, death and sequence IDs.
        nextStates.SetValue(null,__1+(Fighting?.03333f:__1<fastUntil ? .04f : .066667f));
        if ((float)nextRoster.GetValue(null)>__1+1f) nextRoster.SetValue(null,__1+1f);
    }
    static void Borrowed(float __0)
    {
        float next=(float)nextBorrowed.GetValue(null);
        float delay=Fighting?.03333f:.05f;
        if (next>__0+delay && next<=__0+.101f) nextBorrowed.SetValue(null,__0+delay);
    }
}
