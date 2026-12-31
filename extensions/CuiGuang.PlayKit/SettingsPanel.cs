using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace CuiGuang.PlayKit;

internal sealed class SettingsPanel : UserControl,IDisposable
{
    const string Muted="#A1B8CA", Accent="#63E4C6";
    static readonly (string Key,string Label)[] Actions=[
        ("W","前进"), ("S","后退"), ("A","向左"), ("D","向右"), ("Space","跳跃"),
        ("E","交互"), ("M","地图"), ("F","路线"), ("P","暂停"), ("R","重试")];
    static readonly string[] Prefix=["","hold:","double:"];
    readonly Workshop? workshop;
    readonly SpatialBus audio;
    readonly string? scope;
    Options saved;
    readonly Action<Options> applyWindow;
    readonly TextBlock notice=Ui.Text("设置只在应用后写入本机。试听期间可实时调整分组音量。",13,Muted);
    readonly StackPanel bindings=new();
    Options draft;
    string? wav;
    TextBox? capture;
    SoundGroup group;
    bool blocked,loop;
    Vector3 origin=new(1.4f,0,1);
    CheckBox fullscreen=null!;

    public SettingsPanel(Workshop workshop,Action<Options> applyWindow) : this(workshop,applyWindow,null) {}
    public SettingsPanel(string path) : this(null,_=>{},path) {}
    SettingsPanel(Workshop? workshop,Action<Options> applyWindow,string? path)
    {
        this.workshop=workshop;this.applyWindow=applyWindow;
        audio=workshop?.Audio??new();
        scope=path==null?null:Path.GetExtension(path).ToLowerInvariant();
        saved=path==null?workshop!.Settings:ReadOptions(path);
        draft=Copy(saved);
        if(scope!=null)notice.Text="Ctrl + S 保存到项目。可单独应用到本机游戏。";
        Focusable=true;
        Build();
        IsVisibleChanged+=(_,_)=>{
            if(IsVisible)
            {
                audio.Stop(true);
                audio.Mix=draft;
                if(workshop!=null)fullscreen.IsChecked=workshop.Settings.Full;
            }
            else EndPreview();
        };
        Unloaded+=(_,_)=>EndPreview();
        PreviewKeyDown+=(_,e)=>{
            if(capture==null)return;
            e.Handled=true;
            var k=e.Key==Key.System?e.SystemKey:e.Key;
            if(k==Key.Escape){EndCapture();notice.Text="已取消录入。";return;}
            if(k is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt)return;
            CompleteCapture(k.ToString());
        };
        PreviewMouseDown+=(_,e)=>{
            if(capture==null)return;
            e.Handled=true;
            if(e.ChangedButton is MouseButton.Left or MouseButton.Right)CompleteCapture(e.ChangedButton==MouseButton.Left?"Mouse0":"Mouse1");
            else EndCapture();
        };
    }

    static Options Copy(Options input)=>JsonSerializer.Deserialize<Options>(JsonSerializer.Serialize(input))!;
    void EndPreview()
    {
        EndCapture(); audio.Stop(true);
        audio.Mix=workshop?.Settings??saved;
    }
    public void Dispose(){if(workshop==null)audio.Dispose();}
    static string[] Fields(string kind)=>kind switch
    {
        ".cginput"=>["Scheme","Schemes","Sensitivity","Rumble"],
        ".cgaudio"=>["Master","Music","Voice","Effects","Reverb"],
        ".cgdisplay"=>["Full","Fps","Width","Quality","Shake","FontSize","SubtitleColor","Contrast"],
        _=>throw new InvalidDataException("不支持的设置类型")
    };
    static System.Text.Json.Nodes.JsonObject Data(string kind,Options source)
    {
        var root=JsonSerializer.SerializeToNode(source)!.AsObject();
        var selected=new System.Text.Json.Nodes.JsonObject();
        foreach(var key in Fields(kind))selected[key]=root[key]!.DeepClone();
        return selected;
    }
    static Options ReadOptions(string path)
    {
        var data=PanelAssets.Read<System.Text.Json.Nodes.JsonObject>(path,1);
        string kind=Path.GetExtension(path).ToLowerInvariant();
        var keys=Fields(kind);
        if(keys.Any(k=>data[k]==null)||data.Count!=keys.Length)throw new InvalidDataException("资源字段与设置类型不匹配。");
        var o=data.Deserialize<Options>()!;
        var actions=Options.Bindings();
        if(o.Scheme is <0 or >1 || o.SubtitleColor is <0 or >2 || o.Quality is <0 or >2 ||
            o.Width is <800 or >3840 || o.Fps is <24 or >144 || o.FontSize is <12 or >30 ||
            o.Shake is <0 or >1 || o.Sensitivity is <.5 or >2 || o.Reverb is <0 or >.65 ||
            o.Master is <0 or >1 || o.Voice is <0 or >1 || o.Music is <0 or >1 || o.Effects is <0 or >1 ||
            o.Schemes is not {Length:2} || o.Schemes.Any(s=>s==null || s.Count!=actions.Count ||
                actions.Keys.Any(k=>!s.TryGetValue(k,out var chord)||!InputRouter.Valid(chord))))
            throw new InvalidDataException("按键、混音或画面参数无效。");
        return o;
    }
    public bool IsDirty=>scope!=null && !System.Text.Json.Nodes.JsonNode.DeepEquals(Data(scope,draft),Data(scope,saved));
    public static void CreateAsset(string path)=>PanelAssets.Write(path,Data(Path.GetExtension(path).ToLowerInvariant(),new()),false);
    public void SaveAsset(string path)
    {
        ValidateKeys();
        PanelAssets.Write(path,Data(scope!,draft),true);
        saved=Copy(draft);
        notice.Text="已保存到当前资源。";
    }
    void EndCapture()
    {
        if(capture!=null)capture.Background=Ui.Ink("#0A1826");
        capture=null;
    }
    void CompleteCapture(string token)
    {
        var keys=new List<string>();
        foreach(var k in new[]{Key.LeftCtrl,Key.RightCtrl,Key.LeftShift,Key.RightShift,Key.LeftAlt,Key.RightAlt})
            if(Keyboard.IsKeyDown(k))keys.Add(k.ToString());
        keys.Add(token);
        var text=string.Join("+",keys);
        if(capture!=null && Chord(text)!=null){capture.Text=text;notice.Text="已录入 "+text+"，应用后生效。";}
        else notice.Text="组合键最多三个键。Esc 和 F11 保留给窗口操作。";
        EndCapture();
    }
    static string? Chord(string source)
    {
        string[] names=source.Split('+',StringSplitOptions.TrimEntries);
        if(names.Length is <1 or >3)return null;
        for(int i=0;i<names.Length;i++)
        {
            var key=names[i].ToLowerInvariant() switch
            {
                "ctrl" or "control"=>"LeftCtrl","shift"=>"LeftShift","alt"=>"LeftAlt",
                "mouse0"=>"Mouse0","mouse1"=>"Mouse1",_=>names[i]
            };
            if(key is "Mouse0" or "Mouse1"){names[i]=key;continue;}
            if(key.Length==0 || !char.IsLetter(key[0]) || !key.All(char.IsLetterOrDigit) ||
               !Enum.TryParse<Key>(key,true,out var value) || value is Key.F11 or Key.Escape or Key.System or Key.ImeProcessed
               || !InputRouter.Valid(value.ToString())) return null;
            names[i]=value.ToString();
        }
        return names.Distinct().Count()==names.Length ? string.Join("+",names):null;
    }

    static ComboBox Choices(string[] labels,int index,Action<int> changed)
    {
        var box=new ComboBox { ItemsSource=labels,SelectedIndex=index,Padding=new Thickness(6,5,4,5),
            Margin=new Thickness(2,3,2,3),Foreground=Ui.Ink("#112130"),Background=Ui.Ink("#E1EEF2"),FontSize=13 };
        box.SelectionChanged+=(_,_)=>{if(box.SelectedIndex>=0)changed(box.SelectedIndex);};
        return box;
    }
    static CheckBox Toggle(string title,bool initial,Action<bool> changed)
    {
        var check=new CheckBox{Content=title,IsChecked=initial,Foreground=Ui.Ink("#D8E6EF"),Margin=new Thickness(1,7,10,7),FontSize=13};
        check.Checked+=(_,_)=>changed(true);
        check.Unchecked+=(_,_)=>changed(false);
        return check;
    }
    static FrameworkElement Range(string label,double value,double min,double max,Action<double> change,double tick=.01,string format="0%")
    {
        var readout=Ui.Text(value.ToString(format),13,Accent);
        readout.HorizontalAlignment=HorizontalAlignment.Right;
        var slider=new Slider{Minimum=min,Maximum=max,Value=value,TickFrequency=tick,IsSnapToTickEnabled=true,
            IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,7,3,7)};
        slider.ValueChanged+=(_,_)=>{change(slider.Value);readout.Text=slider.Value.ToString(format);};
        return Ui.Split((78,Ui.Text(label,13)),(0,slider),(52,readout));
    }
    static TextBlock Heading(string name)
    {
        var h=Ui.Text(name,16,Accent,true);h.Margin=new Thickness(0,4,0,10);return h;
    }
    static Border Card(StackPanel content)
    {
        var section=Ui.Card(content,"#132232",15);
        section.Margin=new Thickness(5,0,5,5);return section;
    }
    void Build()
    {
        if(Content is DockPanel old)old.Children.Clear();
        if(notice.Parent is Panel messageBar)messageBar.Children.Remove(notice);
        if(bindings.Parent is Panel previous)previous.Children.Remove(bindings);
        var root=new DockPanel();
        var command=Ui.Split((0,notice),(-1,Ui.Btn("还原更改",()=>Reset(false))),(-1,Ui.Btn("恢复默认",()=>Reset(true))),
            (-1,Ui.Btn(scope==null?"应用并保存":"应用到本机",Apply,true)));
        command.Margin=new Thickness(8,8,2,0);Ui.Dock(root,command,Dock.Bottom);
        FrameworkElement columns=scope switch {
            ".cgdisplay"=>Card(Display()),".cginput"=>Card(InputOptions()),".cgaudio"=>Card(Mixer()),
            _=>Ui.Split((0,Card(Display())),(0,Card(InputOptions())),(0,Card(Mixer())))
        };
        root.Children.Add(new ScrollViewer {Content=columns,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
    }
    StackPanel Display()
    {
        var panel=new StackPanel();
        var items=panel.Children;
        items.Add(Heading("画面与辅助"));
        items.Add(Ui.Text("关卡渲染宽度",13,Muted));
        var widths=new[]{800,960,1280,1600,1920,2560,3840,draft.Width}.Distinct().Order().ToArray();
        items.Add(Choices(widths.Select(w=>$"{w}  px").ToArray(),Array.IndexOf(widths,draft.Width),i=>draft.Width=widths[i]));
        items.Add(Ui.Text("画质预设",13,Muted));
        items.Add(Choices(["性能优先","均衡","高画质"],draft.Quality,i=>draft.Quality=i));
        items.Add(Range("帧率上限",draft.Fps,24,144,v=>draft.Fps=(int)v,1,"0"));
        fullscreen=Toggle("全屏显示    F11",draft.Full,b=>draft.Full=b);
        items.Add(fullscreen);
        items.Add(Heading("操作反馈"));
        items.Add(Range("屏幕震动",draft.Shake,0,1,v=>draft.Shake=v));
        items.Add(Heading("字幕与地图"));
        var sample=Ui.Text("已抵达营地，体力恢复。",draft.FontSize);
        string[] colors=["#FFFFFF","#FFF0A9","#8EF4D8"];
        sample.Foreground=Ui.Ink(colors[draft.SubtitleColor]);
        items.Add(Choices(["字幕  ·  白色","字幕  ·  暖黄","字幕  ·  青碧"],draft.SubtitleColor,i=>{draft.SubtitleColor=i;sample.Foreground=Ui.Ink(colors[i]);}));
        sample.HorizontalAlignment=HorizontalAlignment.Center;sample.TextAlignment=TextAlignment.Center;
        items.Add(Range("提示字号",draft.FontSize,12,30,v=>sample.FontSize=draft.FontSize=v,1,"0"));
        items.Add(Ui.Card(sample,"#0B1827",10));
        var legend=Ui.Text("",13);
        void Palette(bool active)
        {
            draft.Contrast=active;
            legend.Text=active?"◆ 蓝色路线      ● 粉色敌人":"◆ 青色路线      ● 红色敌人";
            legend.Foreground=Ui.Ink(active?"#66C7FF":"#56E5CA");
        }
        Palette(draft.Contrast);
        items.Add(Toggle("地图使用蓝粉配色",draft.Contrast,Palette));items.Add(legend);
        return panel;
    }
    StackPanel InputOptions()
    {
        var panel=new StackPanel();
        panel.Children.Add(Heading("键鼠与手柄"));
        panel.Children.Add(Range("摇杆灵敏度",draft.Sensitivity,.5,2,v=>draft.Sensitivity=v,.05,"0.00"));
        panel.Children.Add(Toggle("启用手柄震动",draft.Rumble,b=>draft.Rumble=b));
        panel.Children.Add(Choices(["方案一    WASD","方案二    方向键"],draft.Scheme,i=>{draft.Scheme=i;Rebind();}));
        panel.Children.Add(Ui.Text("可直接输入组合键，如 Ctrl+E。点击录入后按下键盘或鼠标左右键。",12,Muted));
        panel.Children.Add(bindings);Rebind();
        panel.Children.Add(Ui.Text("长按需满 0.45 秒，双击间隔小于 0.32 秒。每项最多三个键。",12,Muted));
        panel.Children.Add(Ui.Btn("重置当前方案",()=>{draft.Schemes[draft.Scheme]=Options.Bindings(draft.Scheme==1);Rebind();}));
        panel.Children.Add(Ui.Text("Xbox 手柄自动识别。左摇杆移动，A 跳跃，X 交互，Y 地图，B 路线。",12,Muted));
        return panel;
    }
    void Rebind()
    {
        bindings.Children.Clear();
        var scheme=draft.Schemes[draft.Scheme];
        foreach(var (key,label) in Actions)
        {
            string binding=scheme[key];
            int type=binding.StartsWith("hold:")?1:binding.StartsWith("double:")?2:0;
            var field=new TextBox {Text=binding[Prefix[type].Length..],Margin=new Thickness(2,4,2,4),MaxLength=64,
                Padding=new Thickness(5,4,4,4),Foreground=Ui.Ink("#EDF8FF"),CaretBrush=Ui.Ink(Accent),FontSize=13,
                Background=Ui.Ink("#0A1826"),BorderBrush=Ui.Ink("#324C60"),VerticalContentAlignment=VerticalAlignment.Center};
            void Update()
            {
                var valid=Chord(field.Text);
                scheme[key]=Prefix[type]+(valid??"");
                field.BorderBrush=Ui.Ink(valid!=null?"#324C60":"#FF867D");
            }
            field.TextChanged+=(_,_)=>Update();
            var mode=Choices(["按下","长按","双击"],type,i=>{type=i;Update();});
            var record=Ui.Btn("录入",()=>{
                Focus();capture=field;
                field.Background=Ui.Ink("#255861");notice.Text="正在录入「"+label+"」的按键。按 Esc 取消。";
            });
            record.Padding=new Thickness(7,5,7,5);
            bindings.Children.Add(Ui.Split((36,Ui.Text(label,13)),(0,field),(67,mode),(-1,record)));
        }
    }
    StackPanel Mixer()
    {
        var panel=new StackPanel();
        var items=panel.Children;
        items.Add(Heading("混音器"));
        items.Add(Range("主音量",draft.Master,0,1,v=>draft.Master=v));
        items.Add(Range("音效",draft.Effects,0,1,v=>draft.Effects=v));
        items.Add(Range("音乐",draft.Music,0,1,v=>draft.Music=v));
        items.Add(Range("对白",draft.Voice,0,1,v=>draft.Voice=v));
        items.Add(Range("环境混响",draft.Reverb,0,.65,v=>draft.Reverb=v));
        items.Add(Heading("空间试听"));
        var name=Ui.Text(wav==null?"尚未载入 WAV":Path.GetFileName(wav),12,Muted);
        name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
        items.Add(Ui.Split((-1,Ui.Btn("导入 WAV",()=>{
            var dlg=new OpenFileDialog {Filter="WAV 音频|*.wav",Title="选择不超过三分钟的 WAV"};
            if(dlg.ShowDialog()==true)
            {
                wav=dlg.FileName;name.Text=Path.GetFileName(wav);name.ToolTip=wav;
                notice.Text="已选择音频。点击播放试听，原文件保持不变。";
            }
        })),(0,name)));
        items.Add(Choices(["音效    ·    空间声源","音乐    ·    居中播放","对白    ·    空间声源"],(int)group,i=>group=(SoundGroup)i));
        items.Add(Range("左右 X",origin.X,-10,10,v=>origin.X=(float)v,.1,"0.0"));
        items.Add(Range("高度 Y",origin.Y,-10,10,v=>origin.Y=(float)v,.1,"0.0"));
        items.Add(Range("纵深 Z",origin.Z,-10,10,v=>origin.Z=(float)v,.1,"0.0"));
        items.Add(Ui.Line(Toggle("墙体遮挡",blocked,b=>blocked=b),Toggle("循环 WAV",loop,b=>loop=b)));
        items.Add(Ui.Line(Ui.Btn("试听音效",()=>Audition(true)),Ui.Btn("播放 WAV",()=>Audition(false),true),Ui.Btn("淡出",()=>audio.Stop())));
        items.Add(Ui.Text("听者位于原点。改变声源位置、分组或遮挡后重新播放。支持最长三分钟的单声道和双声道 WAV。",12,Muted));
        return panel;
    }
    void Audition(bool cue)
    {
        if(!cue && wav==null){notice.Text="请先选择 WAV 文件。";return;}
        try
        {
            var bus=audio;
            bus.Stop(true);bus.Mix=draft;bus.Listen(default);bus.Start();
            if(bus.DeviceError!=null){notice.Text="无法打开音频设备  ·  "+bus.DeviceError;return;}
            if(cue)bus.Add(SpatialBus.Cue(true),origin,group,blocked);
            else bus.PlayWave(wav!,group,origin,loop,blocked);
            notice.Text="已开始试听  ·  "+(cue?"短音效":Path.GetFileName(wav));
        }
        catch(Exception ex){ notice.Text="无法播放  ·  "+ex.GetBaseException().Message; }
    }
    void Reset(bool defaults)
    {
        EndPreview();
        draft=defaults?new Options():Copy(workshop?.Settings??saved);
        audio.Mix=draft;
        Build();notice.Text=defaults?"已载入默认设置，保存后生效。":"已撤销尚未保存的更改。";
    }
    void ValidateKeys()
    {
        for(int i=0;i<2;i++)
        {
            var unique=new Dictionary<string,string>();
            foreach(var (key,label) in Actions)
            {
                string raw=draft.Schemes[i][key];
                string prefix=raw.StartsWith("hold:")?"hold:":raw.StartsWith("double:")?"double:":"";
                var chord=Chord(raw[prefix.Length..]);
                if(chord==null)throw new InvalidDataException($"方案 {i+1} 的「{label}」按键无效。");
                string normalized=prefix+string.Join("+",chord.Split('+').Order());
                if(!unique.TryAdd(normalized,label))
                {
                    throw new InvalidDataException($"方案 {i+1} 的「{unique[normalized]}」和「{label}」按键相同，请调整后保存。");
                }
                draft.Schemes[i][key]=prefix+chord;
            }
        }
    }
    void Apply()
    {
        try
        {
            ValidateKeys();
            if(scope!=null)
            {
                var root=JsonSerializer.SerializeToNode(Options.Load())!.AsObject();
                foreach(var pair in Data(scope,draft))root[pair.Key]=pair.Value!.DeepClone();
                root.Deserialize<Options>()!.Save();
                notice.Text="已应用到本机。关卡下次打开时生效。";return;
            }
            var selected=Copy(draft);selected.Save();
            workshop!.Settings=selected;applyWindow(selected);audio.Mix=draft;
            notice.Text="设置已应用，当前为方案 "+(selected.Scheme+1)+"。";
            notice.ToolTip=Options.Config;
        }
        catch(Exception ex){notice.Text="无法保存设置  ·  "+ex.GetBaseException().Message;}
    }
}
