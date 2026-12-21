using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Il2CppTLD.Cooking;
using LiteNetLib.Utils;
using MelonLoader;
using UnityEngine;

namespace LanDuo;

internal static class GroupExtras
{
    const byte Recipe = 1, Latency = 2;
    static FieldInfo session, peers;
    static MethodInfo ping;
    static Func<int,string> playerName;
    static object current;
    static bool applying;
    static long nextTick;
    static int nextRecipe;
    static string status = "";
    static readonly HashSet<string> known = new(StringComparer.Ordinal);
    static readonly List<string> recipes = new();

    internal static void Install(Assembly mod)
    {
        var net=mod.Network("CoopNetwork");
        session=net.Field("s_Session");
        peers=mod.Network("CoopSession").Field("_peers");
        ping=mod.GetType("LiteNetLib.LiteNetPeer",true).Method("get_Ping");
        playerName=net.Method("PlayerName").CreateDelegate<Func<int,string>>();
        new HarmonyLib.Harmony("lan.duo.recipes").Patch(typeof(RecipeBook).Method("UnlockRecipe"),
            postfix:new HarmonyMethod(typeof(GroupExtras).Method(nameof(Unlocked))));
        BandageRevive.Install(mod);
    }

    static bool Ready() => session!=null && Link.Installed && Link.Active() && Link.Ready() && !Link.Unreachable();
    static bool Session()
    {
        object active=session!=null && Link.Installed && Link.Active()?session.GetValue(null):null;
        if(active!=current) {
            current=active;
            recipes.Clear();
            known.Clear();
            nextTick=0;
            nextRecipe=0;
            status="";
        }
        return active!=null && Ready();
    }

    internal static bool ValidKey(string key) => !string.IsNullOrWhiteSpace(key) && key.Length<=128 &&
        !key.Any(char.IsControl);

    static bool Remember(string key)
    {
        if(!ValidKey(key) || recipes.Count>=256 || !known.Add(key)) return false;
        recipes.Add(key);
        return true;
    }

    static RecipeData Find(string key)
    {
        var book=RecipeBook.Instance;
        if(book==null) return null;
        var all=book.AllRecipes;
        if(all==null) return null;
        foreach(var recipe in all) if(recipe!=null && recipe.IsSpecial && recipe.name==key) return recipe;
        return null;
    }

    static void Unlocked(RecipeData __0,bool __result)
    {
        if(applying || !__result || __0==null || !__0.IsSpecial || !Session()) return;
        if(!Remember(__0.name)) return;
        if(Link.Host()) BroadcastRecipe(__0.name);
        else SendRecipe(0,__0.name);
    }

    static void SendRecipe(int peer,string key) => Link.Send(peer,Link.Party,w=>{w.Put(Recipe); w.Put(key,128);});
    static void BroadcastRecipe(string key)
    {
        foreach(int id in ((IDictionary)peers.GetValue(current)).Keys) SendRecipe(id,key);
    }

    internal static void Receive(int sender,NetDataReader r)
    {
        if(!Session() || r.AvailableBytes is <2 or >512 || (Link.Host()?sender<=0:sender!=0)) return;
        byte type=r.GetByte();
        if(type==Recipe) {
            string key=r.GetString(128);
            if(r.AvailableBytes==0 && ValidKey(key) && Find(key)!=null && Remember(key) && Link.Host()) BroadcastRecipe(key);
        } else if(type==Latency && !Link.Host()) {
            int count=r.GetByte();
            if(count is <1 or >3 || r.AvailableBytes!=count*6) return;
            var rows=new List<string>();
            for(int i=0;i<count;i++) {
                int id=r.GetInt();
                int ms=r.GetUShort();
                if(id<=0 || ms>5000) return;
                rows.Add(Row(id,ms));
            }
            status=string.Join("   ",rows);
        }
    }

    static string Row(int id,int ms)
    {
        string name=playerName(id)??"Player "+id;
        return new string(name.Where(c=>!char.IsControl(c)).Take(18).ToArray())+": "+ms+" ms";
    }

    internal static void Tick()
    {
        try {
            if(!Session() || Environment.TickCount64<nextTick) return;
            nextTick=Environment.TickCount64+1500;
            var book=RecipeBook.Instance;
            if(book!=null && recipes.Count>0) {
                string key=recipes[nextRecipe++%recipes.Count];
                var data=Find(key);
                if(data!=null && !book.IsRecipeUnlocked(data)) {
                    applying=true;
                    try { book.UnlockRecipe(data); } finally { applying=false; }
                }
                if(!Link.Host()) return;
                BroadcastRecipe(key);
            }
            if(!Link.Host()) return;
            var snapshot=new List<(int id,int ms)>();
            foreach(DictionaryEntry entry in (IDictionary)peers.GetValue(current)) {
                int id=(int)entry.Key, ms=(int)ping.Invoke(entry.Value,null);
                if(id>0 && ms>=0 && snapshot.Count<3) snapshot.Add((id,Math.Min(ms,5000)));
            }
            status=string.Join("   ",snapshot.Select(x=>Row(x.id,x.ms)));
            foreach(var entry in snapshot) Link.Send(entry.id,Link.Party,w=>{
                w.Put(Latency); w.Put((byte)snapshot.Count);
                foreach(var item in snapshot) { w.Put(item.id); w.Put((ushort)item.ms); }
            });
        } catch(Exception ex) {
            nextTick=Environment.TickCount64+5000;
            MelonLogger.Warning("LAN Duo group extras: "+ex.Message);
        }
    }

    internal static void Draw()
    {
        if(status.Length>0 && Ready()) GUI.Label(new Rect(16,70,Screen.width-32,24),"RTT ↔ Host   "+status);
    }
}

internal static class BandageRevive
{
    static Func<string[],int> units;
    static string[] bandages;
    static int spending, receiving;
    static HarmonyMethod Hook(string name) => new(typeof(BandageRevive).Method(name));

    internal static void Install(Assembly mod)
    {
        var revive=mod.GetType("TLDMultiplayer.Features.Revive.Revive",true);
        units=revive.Method("Units").CreateDelegate<Func<string[],int>>();
        bandages=(string[])revive.Field("s_Bandages").GetValue(null);
        var h=new HarmonyLib.Harmony("lan.duo.bandage.revive");
        try {
            h.Patch(revive.Method("get_RequireBandage"),postfix:Hook(nameof(Require)));
            h.Patch(revive.Method("get_Bandages"),postfix:Hook(nameof(Bandages)));
            h.Patch(revive.Method("get_Painkillers"),postfix:Hook(nameof(NoPainkillers)));
            h.Patch(revive.Method("Complete"),prefix:Hook(nameof(BeforeComplete)),finalizer:Hook(nameof(AfterComplete)));
            h.Patch(revive.Method("OnMessage"),prefix:Hook(nameof(ReadCount)),finalizer:Hook(nameof(AfterReceive)));
            h.Patch(revive.Method("Revived"),transpiler:Hook(nameof(Health)));
            int patched=0;
            foreach(var nested in revive.GetNestedTypes(BindingFlags.NonPublic))
                foreach(var method in nested.GetMethods(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public))
                    if(method.Name is "<SendRevive>b__0" or "<SendRevive>b__1" or "<OnMessage>b__0") {
                        h.Patch(method,postfix:Hook(nameof(WriteCount)));
                        patched++;
                    }
            if(patched!=3) throw new MissingMethodException("Native revive writers changed");
        } catch { h.UnpatchSelf(); throw; }
    }

    internal static int CountFor(int available) => Math.Clamp(available,1,3);
    internal static float PercentFor(int count) => CountFor(count)*10f;
    static void Require(ref bool __result) { if(Link.Active()) __result=true; }
    static void Bandages(ref int __result) { if(Link.Active()) __result=spending>0?spending:1; }
    static void NoPainkillers(ref int __result) { if(Link.Active()) __result=0; }
    static void BeforeComplete() { if(Link.Active()) spending=CountFor(units(bandages)); }
    static void AfterComplete() => spending=0;
    static void AfterReceive() => receiving=0;
    static void WriteCount(NetDataWriter __0)
    {
        int count=spending>0?spending:receiving;
        if(count>0) __0.Put((byte)CountFor(count));
    }
    static void ReadCount(NetDataReader __1)
    {
        receiving=1;
        if(__1.AvailableBytes!=5) return;
        int position=__1.Position;
        try { __1.GetInt(); receiving=CountFor(__1.GetByte()); }
        finally { __1.SetPosition(position); }
    }
    static float TargetPercent(MelonPreferences_Entry<float> entry) =>
        Link.Active()?PercentFor(receiving):entry.Value;
    static IEnumerable<CodeInstruction> Health(IEnumerable<CodeInstruction> instructions)
    {
        bool found=false;
        foreach(var instruction in instructions) {
            if(instruction.operand is MethodInfo m && m.DeclaringType==typeof(MelonPreferences_Entry<float>) && m.Name=="get_Value") {
                instruction.opcode=OpCodes.Call;
                instruction.operand=typeof(BandageRevive).Method(nameof(TargetPercent));
                found=true;
            }
            yield return instruction;
        }
        if(!found) throw new MissingMethodException("Native revive HP setting changed");
    }
}
