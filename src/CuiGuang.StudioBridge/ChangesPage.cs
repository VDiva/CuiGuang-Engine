using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using CuiGuang.Editor;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    Scene? collaborationBase;
    void RememberBaseline()=>collaborationBase=Scene.Objects.Any(o=>o.CollaborationId!=Guid.Empty) ? Scene.Clone() : null;
    internal EditorPage ChangesPage()
    {
        if(collaborationBase==null)
        {
            var pane=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            pane.Children.Add(Text("为场景建立协作基准",Fg,21,true).Margin(12));
            pane.Children.Add(Text("应用后将为每个对象和组件分配稳定标识。请回主窗口保存场景，再把同一份场景交给队友。",Soft).Margin(12));
            pane.Children.Add(Text("下一次打开此页，可比较磁盘改动，或按对象导出、导入属性变更。",Accent).Margin(12));
            return new EditorPage(pane,()=>false,_=>ApplyWorkspace(()=>SceneChanges.Assign(Scene)));
        }
        var baseline=new SceneChanges(collaborationBase,ProjectRoot);
        var local=new SceneChanges(Scene,ProjectRoot);
        var info=Text("",Accent,13,true);
        var body=new StackPanel();
        var filter=new TextBox { Width=160,Height=26,Margin=new Thickness(6,2,10,2),ToolTip="搜索对象或属性",VerticalContentAlignment=VerticalAlignment.Center };
        var onlyConflicts=new CheckBox {Content="只看冲突",Foreground=B(Fg),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,4,0)};
        var head=new WrapPanel();
        var mergeRows=new List<SceneChanges.Row>();
        var checks=new List<CheckBox>();
        var incoming=default(Scene);
        var incomingStamp=diskVersion;
        bool reviewing=false;
        void Filter()
        {
            int i=0;
            foreach(var child in body.Children.OfType<Border>())
            {
                var row=mergeRows[i++];
                child.Visibility=(row.Conflict || onlyConflicts.IsChecked!=true) &&
                    (row.Change.Name+" "+row.Change.Path).Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        filter.TextChanged+=(_,_)=>Filter();
        onlyConflicts.Click+=(_,_)=>Filter();
        static Grid Columns(params FrameworkElement[] controls)
        {
            var grid=new Grid{Height=36};
            for(int i=0;i<controls.Length;i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(i<2?1.3:1,GridUnitType.Star)});
                Grid.SetColumn(controls[i],i);
                grid.Children.Add(controls[i]);
            }
            return grid;
        }
        string Format(System.Text.Json.Nodes.JsonNode? node)
        {
            var value=node?.ToString()??"默认";
            return value.Length>85 ? value[..85]+"…" : value;
        }
        void Review(List<SceneChanges.Row> rows,bool merge,string title)
        {
            body.Children.Clear(); checks.Clear(); mergeRows=rows;reviewing=merge;
            onlyConflicts.IsChecked=false;filter.Text="";
            int conflicts=rows.Count(x=>x.Conflict);
            info.Text=$"{title}     ·     {rows.Count} 项    /    冲突 {conflicts} 项    "+(merge?"勾选采用传入值，未勾选保留本地值":"勾选要按对象导出的属性");
            foreach(var row in rows)
            {
                var d=row.Change;
                var key=d.Path.Split(" / ");
                string prop=key.Length==3?$"{key[0]}  {key[1][..6]}  {key[2]}":d.Path;
                var check=new CheckBox{IsChecked=row.Accept, Margin=new Thickness(10,9,10,9),
                    Foreground=B(row.Conflict?"#FFBE69":Fg),
                    Content=$"{(row.Conflict?"冲突    ":"")}{d.Name}",
                    ToolTip=$"{d.Owner}\n基准   {d.Before}\n本地   {row.Local}\n传入   {d.After}"};
                check.Checked+=(_,_)=>row.Accept=true;
                check.Unchecked+=(_,_)=>row.Accept=false;
                checks.Add(check);
                var values=Columns(check,Text(prop,Fg).Margin(6),Text(Format(d.Before),Soft).Margin(6),
                    Text(Format(row.Local),row.Conflict?"#FFBE69":Fg).Margin(6),Text(Format(d.After),"#8CDEAD").Margin(6));
                values.ToolTip=check.ToolTip;
                body.Children.Add(Box(values,row.Conflict?"#402E1E":checks.Count%2==0?"#232529":"#2B2D31"));
            }
            if(rows.Count==0)body.Children.Add(Text("没有可比较的属性变化",Soft,14).Margin(20,20));
        }
        void Add(string label,Action handler)
        {
            head.Children.Add(Btn(label,label,()=>{
                try{handler();} catch(Exception e){info.Text=e.GetBaseException().Message; info.ToolTip=info.Text;}
            }).Margin(3,5));
        }
        void Inspect()
        {
            var changes=local.Since(baseline,false);
            Review(baseline.Compare(changes),false,"本地属性改动");
            incoming=null;
        }
        Add("本地改动",Inspect);
        Add("比较磁盘版本",()=>{
            var version=Stamp(FilePath);
            var disk=SceneFile.Load(FilePath);
            if(version!=Stamp(FilePath))throw new IOException("磁盘版本正在变化，请重试。");
            var remote=new SceneChanges(disk,ProjectRoot);
            var rows=local.Compare(remote.Since(baseline,true));
            Review(rows,true,"磁盘改动");
            incomingStamp=version; incoming=disk;
        });
        Add("按对象导出…",()=>{
            if(reviewing)throw new InvalidOperationException("请切换到本地改动后选择需要导出的属性。");
            var changes=mergeRows.Where(r=>r.Accept).Select(r=>r.Change).ToArray();
            if(changes.Length==0)throw new InvalidOperationException("没有选中可导出的属性。");
            var dialog=new SaveFileDialog{Filter="场景变更包|*.cgchanges",FileName="关卡修改-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")};
            if(dialog.ShowDialog(Window.GetWindow(body))!=true)return;
            SceneChanges.Export(dialog.FileName,changes);
            info.Text="已导出 "+changes.Length+" 项属性，每个对象独立保存。请同时分享 .cgchanges 和同名 .actors 目录。";
        });
        Add("导入变更包…",()=>{
            var dialog=new OpenFileDialog{Filter="场景变更包|*.cgchanges"};
            if(dialog.ShowDialog(Window.GetWindow(body))!=true)return;
            var changes=SceneChanges.Import(dialog.FileName);
            Review(local.Compare(changes),true,"变更包");
            incoming=null;
        });
        Add("全选可见",()=>checks.Where(c=>c.IsVisible).ToList().ForEach(c=>c.IsChecked=true));
        Add("取消可见",()=>checks.Where(c=>c.IsVisible).ToList().ForEach(c=>c.IsChecked=false));
        Inspect();
        var columns=Columns(Text("选择对象",Fg,12,true).Margin(12),Text("属性",Fg).Margin(6),Text("共同基准",Soft).Margin(6),
            Text("本地",Fg).Margin(6),Text("传入 / 导出","#8CDEAD").Margin(6));
        var content=Box(Below(Box(head.Margin(8,3),"#26282C"),Below(
            Docked(null,Row(onlyConflicts,Text("搜索",Soft).Margin(4),filter),info.Margin(12,10)),Below(
            Text("比较对象名称、启用、变换、图层、外观和组件标量属性。层级和几何变化请另存副本。",Soft).Margin(12,4,12,12),
            Below(Box(columns,"#303238"),Scroll(body))))),"#1A1C1F");
        return new EditorPage(content,()=>false,_=>{
            if(!reviewing)throw new InvalidOperationException("请先选择磁盘版本或导入变更包。");
            if(incoming!=null && Stamp(FilePath)!=incomingStamp)throw new IOException("文件又已更改，请重新比较。");
            var merged=new SceneChanges(Scene,ProjectRoot).Merge(mergeRows);
            ApplyWorkspace(()=>{
                Scene=merged;
                Scene.SetDocumentPath(FilePath);
                Selected=Math.Clamp(Selected,0,merged.Objects.Count-1);
            });
            if(incoming!=null){diskVersion=incomingStamp; collaborationBase=incoming;}
        });
    }
}

internal sealed partial class SceneChanges
{
    internal static void Export(string manifest,Delta[] changes)
    {
        string dir=manifest+".actors";
        if(Directory.Exists(dir)||File.Exists(manifest))throw new IOException("目标已存在，请另取文件名。");
        Directory.CreateDirectory(dir);
        var groups=changes.GroupBy(d=>d.Owner).ToArray();
        var options=new JsonSerializerOptions{WriteIndented=true};
        foreach(var g in groups)
        {
            using var file=new FileStream(Path.Combine(dir,g.Key.ToString("N")+".cgactor"),FileMode.CreateNew);
            JsonSerializer.Serialize(file,g.ToArray(),options);
        }
        using var index=new FileStream(manifest,FileMode.CreateNew);
        JsonSerializer.Serialize(index,groups.Select(g=>g.Key).ToArray(),options);
    }
    internal static Delta[] Import(string path)
    {
        string dir=path+".actors";
        if(new FileInfo(path).Length>512*1024 || (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("变更包无效。");
        var ids=JsonSerializer.Deserialize<Guid[]>(File.ReadAllBytes(path))??[];
        if(ids.Length>10000 || ids.Length!=ids.Distinct().Count())throw new InvalidDataException("对象索引无效。");
        var rows=new List<Delta>();
        long budget=16*1024*1024;
        foreach(var id in ids)
        {
            var file=new FileInfo(Path.Combine(dir,id.ToString("N")+".cgactor"));
            if((file.Attributes&FileAttributes.ReparsePoint)!=0 || (budget-=file.Length)<0)
                throw new InvalidDataException("不支持链接或过大的变更文件。");
            var group=JsonSerializer.Deserialize<Delta[]>(File.ReadAllBytes(file.FullName))??[];
            if(group.Any(d=>d.Owner!=id) || group.Length+rows.Count>25000)throw new InvalidDataException("变更对象或属性数不匹配。");
            rows.AddRange(group);
        }
        return rows.ToArray();
    }
}
