using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using LiteNetLib.Utils;

namespace LanDuo;

// Windows default input and output. The driver owns the buffers while queued.
// No native callbacks enter Unity, and no samples ever go to a file.
internal sealed class WaveDevice : IDisposable
{
    const string Api="winmm.dll";
    const uint Mapper=uint.MaxValue;
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    struct Format {
        public ushort Tag,Channels;
        public uint Rate,Bytes;
        public ushort Align,Bits,Extra;
        internal static Format Pcm(bool input) {
            ushort n=(ushort)(input?1:2);
            return new Format{Tag=1,Channels=n,Rate=16000,Bytes=32000u*n,Align=(ushort)(2*n),Bits=16};
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header {
        public IntPtr Data;
        public uint Length,Recorded;
        public IntPtr User;
        public uint Flags,Loops;
        public IntPtr Next,Reserved;
    }
    [DllImport(Api)] static extern uint waveInOpen(out IntPtr h,uint id,ref Format f,IntPtr cb,IntPtr obj,uint flags);
    [DllImport(Api)] static extern uint waveInStart(IntPtr h);
    [DllImport(Api)] static extern uint waveInReset(IntPtr h);
    [DllImport(Api)] static extern uint waveInClose(IntPtr h);
    [DllImport(Api)] static extern uint waveInPrepareHeader(IntPtr h,IntPtr p,uint size);
    [DllImport(Api)] static extern uint waveInUnprepareHeader(IntPtr h,IntPtr p,uint size);
    [DllImport(Api)] static extern uint waveInAddBuffer(IntPtr h,IntPtr p,uint size);
    [DllImport(Api)] static extern uint waveOutOpen(out IntPtr h,uint id,ref Format f,IntPtr cb,IntPtr obj,uint flags);
    [DllImport(Api)] static extern uint waveOutReset(IntPtr h);
    [DllImport(Api)] static extern uint waveOutClose(IntPtr h);
    [DllImport(Api)] static extern uint waveOutPrepareHeader(IntPtr h,IntPtr p,uint size);
    [DllImport(Api)] static extern uint waveOutUnprepareHeader(IntPtr h,IntPtr p,uint size);
    [DllImport(Api)] static extern uint waveOutWrite(IntPtr h,IntPtr p,uint size);
    static readonly uint Size=(uint)Marshal.SizeOf<Header>();
    static readonly int Flags=(int)Marshal.OffsetOf<Header>("Flags");
    static readonly int Recorded=(int)Marshal.OffsetOf<Header>("Recorded");
    readonly bool input;
    readonly IntPtr[] headers;
    IntPtr handle;
    int cursor;
    static void Check(uint result) { if(result!=0) throw new InvalidOperationException("WinMM "+result); }
    internal static uint Query(bool input)
    {
        var format=Format.Pcm(input);
        // WAVE_FORMAT_QUERY asks about format support only. It never opens a stream.
        return input ? waveInOpen(out _,Mapper,ref format,IntPtr.Zero,IntPtr.Zero,1)
                     : waveOutOpen(out _,Mapper,ref format,IntPtr.Zero,IntPtr.Zero,1);
    }
    internal WaveDevice(bool input)
    {
        this.input=input; headers=new IntPtr[input?6:3];
        var fmt=Format.Pcm(input);
        uint bytes=(uint)(input?Speech.Length:2*Speech.Length);
        Check(input ? waveInOpen(out handle,Mapper,ref fmt,IntPtr.Zero,IntPtr.Zero,0)
                    : waveOutOpen(out handle,Mapper,ref fmt,IntPtr.Zero,IntPtr.Zero,0));
        try {
            for(int i=0;i<headers.Length;i++) {
                var p=Marshal.AllocHGlobal((int)(Size+bytes));
                var h=new Header{Data=p+(int)Size,Length=bytes};
                Marshal.StructureToPtr(h,p,false);
                uint status=input?waveInPrepareHeader(handle,p,Size):waveOutPrepareHeader(handle,p,Size);
                if(status!=0) { Marshal.FreeHGlobal(p); Check(status); }
                headers[i]=p;
                if(input) Check(waveInAddBuffer(handle,p,Size));
            }
            if(input) Check(waveInStart(handle));
        } catch { Dispose(); throw; }
    }
    internal bool Captured => (Marshal.ReadInt32(headers[cursor],Flags)&1)!=0;
    internal bool Read(byte[] data)
    {
        var p=headers[cursor];
        if((Marshal.ReadInt32(p,Flags)&1)==0) return false;
        int n=Math.Clamp(Marshal.ReadInt32(p,Recorded),0,data.Length);
        Marshal.Copy(p+(int)Size,data,0,n);
        if(n<data.Length) Array.Clear(data,n,data.Length-n);
        Marshal.WriteInt32(p,Recorded,0);
        Check(waveInAddBuffer(handle,p,Size));
        cursor=(cursor+1)%headers.Length;
        return true;
    }
    internal bool Available => (Marshal.ReadInt32(headers[cursor],Flags)&16)==0;
    internal void Write(short[] pcm)
    {
        var p=headers[cursor];
        Marshal.Copy(pcm,0,p+(int)Size,pcm.Length);
        Check(waveOutWrite(handle,p,Size));
        cursor=(cursor+1)%headers.Length;
    }
    public void Dispose()
    {
        if(handle==IntPtr.Zero) return;
        if(input) waveInReset(handle); else waveOutReset(handle);
        foreach(var p in headers) {
            if(p==IntPtr.Zero) continue;
            uint result=input?waveInUnprepareHeader(handle,p,Size):waveOutUnprepareHeader(handle,p,Size);
            // Never free memory still owned by a driver.
            if(result==0) Marshal.FreeHGlobal(p);
        }
        if(input) waveInClose(handle); else waveOutClose(handle);
        handle=IntPtr.Zero;
    }
}

internal sealed class Speech
{
    internal const int Length=640; // 320 mono samples at 16 kHz, 20 ms, little endian
    internal uint Sequence;
    internal byte[] Data;
    internal int Room;
    internal long At;
    internal void Write(NetDataWriter w) {
        w.Put((byte)1); w.Put(Room); w.Put(Sequence); w.Put(Data,0,Length);
    }
    internal static Speech Read(NetDataReader r,int room) {
        if(r.AvailableBytes!=Length+9 || r.GetByte()!=1 || r.GetInt()!=room) return null;
        return new Speech{Room=room,Sequence=r.GetUInt(),Data=r.GetRemainingBytes(),At=Environment.TickCount64};
    }
    internal static int SceneId(string scene) {
        uint h=2166136261;
        foreach(char c in scene) h=unchecked((h^c)*16777619);
        return (int)h;
    }
    internal static float Gain(float metres)
    {
        if(!float.IsFinite(metres) || metres<0 || metres>=40) return 0;
        if(metres<=3) return 1;
        float v=(40-metres)/37;
        return v/(1+.065f*(metres-3));
    }
    internal static float Peak(byte[] data)
    {
        int peak=0;
        for(int i=0;i<Length;i+=2)
            peak=Math.Max(peak,Math.Abs((int)(short)(data[i]|data[i+1]<<8)));
        return peak/32768f;
    }
    // Control loud peaks before applying distance and stereo position.
    // Each packet contains 20 ms of audio, so we can see peaks without delaying playout.
    internal sealed class Mixer
    {
        float previous;
        internal void Reset() => previous=0;
        static float Limit(float x) {
            float excess=MathF.Abs(x)-25000;
            if(excess<=0) return x;
            return MathF.CopySign(25000+7000*excess/(7000+excess),x);
        }
        internal void Render(byte[] data,short[] stereo,float volume,float proximity,float pan)
        {
            volume=float.IsFinite(volume)?Math.Clamp(volume,0,10):0;
            proximity=float.IsFinite(proximity)?Math.Clamp(proximity,0,1):0;
            pan=float.IsFinite(pan)?Math.Clamp(pan,-1,1):0;
            float target=Math.Min(volume,.76f/Math.Max(.001f,Peak(data)));
            float start=previous>0?Math.Min(previous,volume):target;
            float next=target<start?target:start+.08f*(target-start);
            float l=proximity*MathF.Sqrt(1-.8f*Math.Max(0,pan));
            float r=proximity*MathF.Sqrt(1+.8f*Math.Min(0,pan));
            for(int i=0;i<Length;i+=2) {
                float factor=start+(next-start)*Math.Min(1f,(i+2)/(next<start?32f:Length));
                float sample=Limit((short)(data[i]|data[i+1]<<8)*factor);
                stereo[i]=(short)(sample*l);
                stereo[i+1]=(short)(sample*r);
            }
            previous=next;
        }
    }
}

// Small bounded sequence window. Late or duplicate speech cannot back up the
// reliable channel or play seconds later. Insert silence for a missing frame.
internal sealed class Playout
{
    readonly Dictionary<uint,Speech> buffer=new();
    uint next;
    long firstAt, latestAt;
    bool live, started;
    internal void Clear() { buffer.Clear(); live=started=false; }
    internal bool Add(Speech f)
    {
        int gap=unchecked((int)(f.Sequence-next));
        if(live && gap<0 && (started || gap < -3)) return false;
        if(!live || gap>=10 || f.At-latestAt>350) {
            Clear(); next=f.Sequence; firstAt=f.At; live=true;
        } else if (gap<0) next=f.Sequence;
        if(buffer.Count>=12 || !buffer.TryAdd(f.Sequence,f)) return false;
        latestAt=f.At;
        return true;
    }
    internal bool Ready(long now) => live && buffer.Count>0 && (started || buffer.Count>=3 || now-firstAt>=60);
    internal bool Take(long now,out byte[] sample)
    {
        sample=null;
        if(!Ready(now)) return false;
        if(now-latestAt>220) { Clear(); return false; }
        started=true;
        if(buffer.Remove(next++,out var f) && now-f.At<=220) sample=f.Data;
        return true;
    }
}

internal sealed class AudioPump : IDisposable
{
    readonly object gate=new();
    readonly Queue<Speech> tx=new();
    readonly Playout rx=new();
    readonly Thread worker;
    volatile bool quit, talk;
    volatile float gain, pan, volume;
    internal volatile bool Open;
    internal volatile float Meter;
    internal volatile string Error;
    int generation, inputGeneration;
    long tick,lastPacket;
    internal AudioPump()
    {
        worker=new Thread(Run){IsBackground=true,Name="LAN Duo voice"};
        worker.Start();
    }
    internal void Update(bool pressed,float level,float direction,float boost=1)
    {
        lock(gate) {
            if(pressed!=talk) { inputGeneration++; tx.Clear(); Meter=0; }
            talk=pressed; gain=level; pan=direction; volume=boost;
            if(level<=0) { rx.Clear(); lastPacket=0; }
            tick=Environment.TickCount64;
        }
    }
    internal void Reset()
    {
        lock(gate) {
            generation++; inputGeneration++; talk=false; gain=Meter=0;
            lastPacket=0; rx.Clear(); tx.Clear();
        }
    }
    internal bool Play(Speech f)
    {
        lock(gate) {
            if(gain<=0 || !rx.Add(f)) return false;
            lastPacket=f.At; return true;
        }
    }
    internal Speech Next()
    {
        lock(gate) {
            while(talk && tx.Count!=0) {
                var f=tx.Dequeue();
                if(Environment.TickCount64-f.At<=120) return f;
            }
            return null;
        }
    }
    void Run()
    {
        WaveDevice mic=null,speaker=null;
        var stereo=new short[Speech.Length];
        var mixer=new Speech.Mixer();
        int epoch=-1,press=-1;
        long retryIn=0,retryOut=0;
        try {
            while(!quit) {
                var now=Environment.TickCount64;
                bool capture,listen,ready;
                int gen,btn;
                lock(gate) {
                    gen=generation; btn=inputGeneration;
                    capture=talk && now-tick<180;
                    listen=gain>0 && lastPacket!=0 && now-tick<300 && now-lastPacket<700;
                    ready=rx.Ready(now);
                }
                if(!capture || btn!=press) { mic?.Dispose(); mic=null; Open=false; press=btn; }
                if(!listen || epoch!=gen) { speaker?.Dispose(); speaker=null; epoch=gen; mixer.Reset(); }
                if(capture && now>=retryIn) {
                    try {
                        mic??=new WaveDevice(true); Open=true;
                        for(int i=0;i<6 && talk && mic.Captured;i++) {
                            byte[] data=new byte[Speech.Length];
                            if(!mic.Read(data)) break;
                            lock(gate) {
                                if(!talk || btn!=inputGeneration) break;
                                while(tx.Count>=5) tx.Dequeue();
                                Meter=Math.Max(Meter*.75f,Speech.Peak(data));
                                tx.Enqueue(new Speech{Data=data,At=now});
                            }
                        }
                    } catch(Exception e) {
                        Error="Микрофон недоступен • "+e.Message;
                        mic?.Dispose(); mic=null; Open=false; retryIn=now+3000;
                    }
                }
                if(listen && ready && now>=retryOut) {
                    try {
                        speaker??=new WaveDevice(false);
                        for(int i=0;i<3 && speaker.Available;i++) {
                            byte[] pcm;
                            lock(gate) { if(gen!=generation || !rx.Take(now,out pcm)) break; }
                            if(pcm==null) Array.Clear(stereo);
                            else mixer.Render(pcm,stereo,volume,gain,pan);
                            speaker.Write(stereo);
                        }
                    } catch(Exception e) {
                        Error="Звук недоступен • "+e.Message;
                        speaker?.Dispose(); speaker=null; retryOut=now+3000;
                    }
                }
                Thread.Sleep(capture || listen ? 4 : 12);
            }
        } finally { mic?.Dispose(); speaker?.Dispose(); Open=false; }
    }
    public void Dispose() { Reset(); quit=true; worker.Join(350); }
}
