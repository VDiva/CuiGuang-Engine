using System.IO;
using System.Numerics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CuiGuang.PlayKit;

public enum SoundGroup { Effect, Music, Dialogue }
public sealed class SpatialBus : ISampleProvider, IDisposable
{
    const int Rate=44100;
    sealed class Voice(float[] clip,Vector3 position,SoundGroup group,bool blocked,bool loop,float volume)
    {
        public readonly float[] Samples=clip;
        public readonly Vector3 Origin=position;
        public readonly SoundGroup Bus=group;
        public readonly bool Blocked=blocked,Repeat=loop;
        public int Cursor;
        public float Volume=volume,Filter;
        public int Fade=-1;
    }
    readonly List<Voice> voices=[];
    readonly float[] echo=new float[11902];
    int head;
    WaveOutEvent? output;
    Vector3 ear;
    public Options Mix {get;set;}=new();
    public WaveFormat WaveFormat {get;}=WaveFormat.CreateIeeeFloatWaveFormat(Rate,2);
    public string? DeviceError {get;private set;}
    public void Listen(Vector3 position) {lock(voices) ear=position;}
    public void Start()
    {
        if(output!=null||DeviceError!=null)return;
        try
        {
            output=new WaveOutEvent{DesiredLatency=85,NumberOfBuffers=3};
            output.Init(new SampleToWaveProvider16(this));output.Play();
        }
        catch(Exception ex){DeviceError=ex.Message;output?.Dispose();output=null;}
    }
    public void Stop(bool immediate=false)
    {
        lock(voices)
        {
            if(immediate){voices.Clear();Array.Clear(echo);}
            else foreach(var v in voices)v.Fade=Rate/5;
        }
    }
    public void Add(float[] clip,Vector3 origin,SoundGroup bus=SoundGroup.Effect,bool blocked=false,bool loop=false,float volume=1)
    {
        if(clip.Length==0)return;
        lock(voices)
        {
            if(voices.Count>=32) voices.RemoveAt(0);
            voices.Add(new(clip,origin,bus,blocked,loop,volume));
        }
    }
    public void PlayWave(string file,SoundGroup bus,Vector3 origin,bool loop=false,bool blocked=false,float volume=1)
    {
        using var reader=new WaveFileReader(file);
        if(reader.TotalTime.TotalSeconds>180 || reader.WaveFormat.Channels is <1 or >2)throw new InvalidDataException("请选用不超过 3 分钟的单声道或双声道 WAV");
        ISampleProvider source=reader.ToSampleProvider();
        if(source.WaveFormat.Channels==2)source=new StereoToMonoSampleProvider(source);
        if(source.WaveFormat.SampleRate!=Rate)source=new WdlResamplingSampleProvider(source,Rate);
        var data=new List<float>();var buffer=new float[4096];int n;
        while((n=source.Read(buffer,0,buffer.Length))>0 && data.Count<180*Rate)data.AddRange(buffer.AsSpan(0,n));
        Add(data.ToArray(),origin,bus,blocked,loop,volume);
    }
    // Short non-musical contact and pickup cues.
    public static float[] Cue(bool impact)
    {
        var data=new float[Rate/4];
        var random=new Random(21);
        for(int i=0;i<data.Length;i++)
        {
            float t=(float)i/Rate;
            data[i]=MathF.Exp(-t*22)*.56f*(impact?
                .6f*MathF.Sin(640*t)+.4f*(random.NextSingle()*2-1):MathF.Sin(t*(4220+2900*t)));
        }
        return data;
    }
    public int Read(float[] buffer,int offset,int count)
    {
        Array.Clear(buffer,offset,count);
        lock(voices)
        {
            foreach(var v in voices)
            {
                Vector3 d=v.Bus==SoundGroup.Music?default:v.Origin-ear;
                float pan=d.X/Math.Max(2,d.Length());
                double group=v.Bus switch{SoundGroup.Dialogue=>Mix.Voice,SoundGroup.Music=>Mix.Music,_=>Mix.Effects};
                float attenuation=(float)(v.Volume*group/(1+d.LengthSquared()*.052)*(v.Blocked?.38:1));
                float l=attenuation*MathF.Sqrt(.5f-.5f*pan), r=attenuation*MathF.Sqrt(.5f+.5f*pan);
                for(int i=offset;i+1<offset+count;i+=2)
                {
                    if(v.Fade==0)break;
                    if(v.Cursor>=v.Samples.Length){if(!v.Repeat)break;v.Cursor=0;}
                    float env=Math.Min(1,v.Cursor/220f)*Math.Min(1,(v.Samples.Length-v.Cursor)/441f);
                    if(v.Fade>0) env*=v.Fade--/(Rate/5f);
                    v.Filter+=(v.Samples[v.Cursor++]-v.Filter)*(v.Blocked?.085f:1);
                    buffer[i]+=l*v.Filter*env;buffer[i+1]+=r*v.Filter*env;
                }
            }
            voices.RemoveAll(v=>v.Fade==0 || (!v.Repeat && v.Cursor>=v.Samples.Length));
            for(int i=offset;i<offset+count;i++)
            {
                float reflected=echo[head];
                echo[head]=buffer[i]+reflected*.32f;head=(head+1)%echo.Length;
                buffer[i]=(float)Math.Clamp((buffer[i]+reflected*Mix.Reverb)*Mix.Master,-1,1);
            }
        }
        return count;
    }
    public void Dispose(){output?.Dispose();output=null;}
}
