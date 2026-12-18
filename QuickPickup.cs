using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

// Ask the normal host authority for one short reservation while the guest aims.
// No claim, Pending, PerformInteraction, or inventory changes on hover.
internal static class QuickPickup
{
    internal static bool Enabled, Prefetch=true;
    static FieldInfo claims, pending, release, world, scene, claimKey, claimArea, claimTime, claimGear, manager, interval;
    static MethodInfo take, drop, tracked;
    static Func<string,int> holder;
    static Func<bool> blocked;
    static Func<int> me;
    static Type claimType;
    static object sync;
    static string key, area;
    static IntPtr candidate, reserved;
    static float since, expires, checkAt, nextTry;
    static bool confirmed, tried, abandoned;
    static int hits, faults;
    internal static bool Busy => key!=null;
    

    internal static void Install(Assembly mod)
    {
        var session=mod.Network("CoopSession");
        manager=session.Field("_net");
        interval=mod.GetType("LiteNetLib.LiteNetManager",true).Field("UpdateTime");
        new HarmonyLib.Harmony("lan.duo.cadence").Patch(session.Method("CreateManager"),
            postfix:new HarmonyMethod(typeof(QuickPickup).Method(nameof(Cadence))));
        var w=mod.Network("World.WorldSync");
        var hold=mod.Network("World.GearHold");
        claims=hold.Field("s_Claims"); pending=hold.Field("s_Pending"); release=hold.Field("s_Release");
        world=w.Field("<Instance>k__BackingField"); scene=w.Field("_scene");
        tracked=w.Method("IsWorldItem"); take=w.Method("LockItem"); drop=w.Method("UnlockItem");
        holder=w.Method("HolderOf").CreateDelegate<Func<string,int>>();
        blocked=hold.Method("ReplayBlocked").CreateDelegate<Func<bool>>();
        me=mod.Network("CoopNetwork").Method("get_LocalPlayerId").CreateDelegate<Func<int>>();
        claimType=hold.GetNestedType("Claim",BindingFlags.Public|BindingFlags.NonPublic);
        claimKey=claimType.Field("Key"); claimArea=claimType.Field("Scene");
        claimTime=claimType.Field("At"); claimGear=claimType.Field("Gear");
        var h=new HarmonyLib.Harmony("lan.duo.pickup");
        try {
            h.Patch(hold.Method("OnLock"),prefix:new HarmonyMethod(typeof(QuickPickup).Method(nameof(Reply))));
            h.Patch(hold.Method("Gate"),prefix:new HarmonyMethod(typeof(QuickPickup).Method(nameof(Press))));
            h.Patch(hold.Method("Reset"),prefix:new HarmonyMethod(typeof(QuickPickup).Method(nameof(Reset))));
            Enabled=true;
        } catch { h.UnpatchSelf(); throw; }
    }

    static void Cadence(object __instance)
    {
        var net=manager.GetValue(__instance);
        if(net!=null && (int)interval.GetValue(net)>5) interval.SetValue(net,5);
    }
    static void Reset() {
        try { if(key!=null) Release(); } catch { Clear(); }
        candidate=IntPtr.Zero; nextTry=checkAt=0; tried=false;
    }
    static void Clear() { key=area=null; reserved=IntPtr.Zero; confirmed=abandoned=false; sync=null; }
    static void Release()
    {
        var w=sync; string k=key,s=area;
        Clear();
        if(k!=null && w!=null && world.GetValue(null)==w && Link.Active() && !Link.Host())
            drop.Invoke(w,new object[]{s,k});
    }
    static bool Reply(string __0,int __1,int __2)
    {
        if(key==null || key!=__0) return true;
        if(__1!=__2 || __1<0 || sync!=world.GetValue(null) || (string)scene.GetValue(sync)!=area ||
            pending.GetValue(null)!=null || ((IDictionary)claims.GetValue(null)).Contains(key)) {
            Clear();
            return true;
        }
        confirmed=true;
        return false; // GearHold would release this grant as a late click.
    }
    internal static bool Usable(bool granted, int owner,int local,bool sameGear,bool sameWorld,float remaining) =>
        granted && local>0 && owner==local && sameGear && sameWorld && remaining>0;
    static void Press(string __0,GearItem __1)
    {
        if(key==null || key!=__0) return;
        try {
            float now=Time.unscaledTime;
            bool valid=Usable(confirmed && !abandoned,holder(key),me(),__1!=null && __1.Pointer==reserved,
                Link.Connected() && !Link.Host() && world.GetValue(null)==sync && area==(string)scene.GetValue(sync),expires-now);
            if (!valid || pending.GetValue(null)!=null) return;
            var map=(IDictionary)claims.GetValue(null);
            if(map.Contains(key)) return;
            var c=Activator.CreateInstance(claimType,true);
            claimKey.SetValue(c,key); claimArea.SetValue(c,area); claimTime.SetValue(c,now); claimGear.SetValue(c,__1);
            map.Add(key,c);
            if(++hits==1 || hits%25==0) MelonLogger.Msg("Duo pickup: host grant available before click, count "+hits);
        } catch(Exception e) { MelonLogger.Warning("Duo pickup fallback: "+e.Message); }
        finally {
            // Gate runs unconditionally. It either adopts the confirmed claim or
            // issues its own normal request and waits for the host.
            Clear();
        }
    }
    static GearItem Focus()
    {
        if(!Application.isFocused || blocked() || pending.GetValue(null)!=null) return null;
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm==null || pm.GetControlMode()!=PlayerControlMode.Normal) return null;
        var interaction=pm.ActiveInteraction;
        if(interaction!=null && !interaction.CanInteract) return null;
        GameObject obj=interaction?.GetInteractiveObject();
        if(obj==null && pm.HasInteractiveObjectUnderCrossHair()) {
            var panel=InterfaceManager.GetPanel<Panel_HUD>();
            if(panel!=null) obj=panel.m_PreviousItemUnderCrosshairs;
        }
        if(obj==null || !obj.activeInHierarchy) return null;
        var gear=obj.GetComponent<GearItem>();
        if(gear==null || gear.m_InPlayerInventory || gear.m_InsideContainer || gear.NonInteractive ||
            gear.m_CookingPotItem!=null || gear.m_MissionObject!=null) return null;
        var t=GameManager.GetPlayerTransform();
        return t!=null && (obj.transform.position-t.position).sqrMagnitude<12.25f ? gear : null;
    }
    internal static void Tick()
    {
        try {
            if(!Prefetch || !Link.Connected() || Link.Host() || JointWork.Busy) {
                if(key!=null) Release();
                candidate=IntPtr.Zero; return;
            }
            float now=Time.unscaledTime;
            if(now<checkAt) return;
            checkAt=now+.016f;
            if(Recovery.Resyncing) return;
            var gear=Focus();
            IntPtr id=gear==null ? IntPtr.Zero : gear.Pointer;
            if(key!=null) {
                // Do not queue an unlock ahead of an unseen grant in the same
                // scene. A quick second click can still use the normal Gate.
                if(id!=reserved || now>=expires) abandoned=true;
                if(world.GetValue(null)!=sync || (string)scene.GetValue(sync)!=area ||
                    (abandoned && (confirmed || now>expires+1.5f))) Release();
            }
            if(id!=candidate) { candidate=id; since=now; tried=false; return; }
            if(id==IntPtr.Zero || tried || key!=null || now-since<.022f || now<nextTry) return;
            tried=true;
            string guid=ObjectGuid.MaybeGetGuidFromGameObject(gear.gameObject);
            var w=world.GetValue(null);
            if(string.IsNullOrEmpty(guid) || w==null || !(bool)tracked.Invoke(w,new object[]{guid})) return;
            string k="gear:"+guid;
            if(holder(k)>=0 || ((IDictionary)claims.GetValue(null)).Contains(k)) return;
            foreach(var r in (System.Collections.Generic.List<(string,string,float)>)release.GetValue(null))
                if(r.Item2==k) return;
            nextTry=now+.12f;
            var where=(string)take.Invoke(w,new object[]{k});
            if(string.IsNullOrEmpty(where)) return;
            sync=w; area=where; key=k; reserved=id; expires=now+.85f; confirmed=false;
        } catch(Exception e) {
            try { Release(); } catch { Clear(); }
            if(++faults<=2) MelonLogger.Warning("Duo hover fallback: "+e);
            if(faults>=3) Enabled=false;
        }
    }
}
