using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge;

internal static class PropertyMatrix
{
    static readonly string[] Fields = ["对象名称", "启用", "层", "位置 X", "位置 Y", "位置 Z", "旋转 X", "旋转 Y", "旋转 Z", "缩放 X", "缩放 Y", "缩放 Z"];
    internal sealed class Draft(GameObject item)
    {
        static string F(float n) => n.ToString("R", CultureInfo.InvariantCulture);
        static string[] Read(GameObject o) => [o.Name, o.Enabled ? "1" : "0", o.Layer.ToString(),
            F(o.Position.X), F(o.Position.Y), F(o.Position.Z), F(o.Rotation.X), F(o.Rotation.Y), F(o.Rotation.Z),
            F(o.Scale.X), F(o.Scale.Y), F(o.Scale.Z)];
        readonly string[] original = Read(item);
        readonly string[] values = Read(item);
        public string this[int i] { get => values[i]; set => values[i] = value; }
        public bool Changed => !original.SequenceEqual(values);
        internal Action Prepare()
        {
            var name = values[0].Trim();
            if (name.Length is 0 or > 256 || name.Any(char.IsControl)) throw new InvalidDataException("请输入有效名称。");
            if (values[1] is not ("0" or "1")) throw new InvalidDataException($"{name} 的启用值须为 1 或 0。");
            if (!int.TryParse(values[2],out int layer) || (uint)layer >= 32) throw new InvalidDataException($"{name} 的层须在 0 到 31 之间。");
            var v = new float[9];
            for (int i=0;i<v.Length;i++)
                if (!float.TryParse(values[i+3], NumberStyles.Float,CultureInfo.InvariantCulture,out v[i]) || !float.IsFinite(v[i]))
                    throw new InvalidDataException($"{name} 的{Fields[i+3]}不是有效数字。");
            bool enabled = values[1] == "1";
            return () =>
            {
                item.Name = name; item.Layer = layer; item.Enabled = enabled;
                item.Position = new(v[0],v[1],v[2]); item.Rotation = new(v[3],v[4],v[5]); item.Scale = new(v[6],v[7],v[8]);
            };
        }
    }

    internal static EditorPage Open(Scene scene, int[] ids, Action<Action> apply)
    {
        var subset = ids.Distinct().ToHashSet();
        bool selectedOnly = subset.Count > 1;
        var rows = scene.Objects.Select(o => new Draft(o)).ToArray();
        var selected = subset.Select(i => rows[i]).ToHashSet();
        var table = new DataGrid
        {
            Background=B(Dark), Foreground=B(Fg), RowBackground=B(Bg), AlternatingRowBackground=B("#282828"),
            GridLinesVisibility=DataGridGridLinesVisibility.All, HorizontalGridLinesBrush=B(Edge), VerticalGridLinesBrush=B(Edge),
            BorderThickness=new(0), RowHeight=29,ColumnHeaderHeight=33,HeadersVisibility=DataGridHeadersVisibility.Column,
            EnableRowVirtualization=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
            CanUserReorderColumns=false, SelectionUnit=DataGridSelectionUnit.FullRow, SelectionMode=DataGridSelectionMode.Extended
        };
        table.ColumnHeaderStyle=new Style(typeof(DataGridColumnHeader)) { Setters={
            new Setter(Control.BackgroundProperty,B(Header)),new Setter(Control.ForegroundProperty,B(Accent)),
            new Setter(Control.PaddingProperty,new Thickness(8,0,4,0)), new Setter(Control.BorderBrushProperty,B(Edge)),
            new Setter(Control.BorderThicknessProperty,new Thickness(0,0,1,1)) } };
        for(int i=0;i<Fields.Length;i++)
            table.Columns.Add(new DataGridTextColumn {Header=Fields[i], Width=i==0?200:i<3?65:93,
                Binding=new Binding($"[{i}]") { Mode=BindingMode.TwoWay },
                ElementStyle=new Style(typeof(TextBlock)) {Setters={new Setter(FrameworkElement.VerticalAlignmentProperty,
                    VerticalAlignment.Center),new Setter(FrameworkElement.MarginProperty,new Thickness(8,0,0,0))}} });
        table.FrozenColumnCount=1;
        var past=new List<Change[]>(); var future=new List<Change[]>();
        var count=Text("",Accent);
        void Count() => count.Text=$"{table.SelectedItems.Count} / {table.Items.Count} 行";
        void Push(Change[] changes)
        {
            if (changes.Length==0) return;
            if(past.Count==100) past.RemoveAt(0);
            past.Add(changes); future.Clear();
        }
        table.CellEditEnding+=(_,e)=>
        {
            if(e.EditAction!=DataGridEditAction.Commit || e.EditingElement is not TextBox box) return;
            int col=e.Column.DisplayIndex;
            var row=(Draft)e.Row.Item;
            if(row[col]!=box.Text) Push([new(row,col,row[col],box.Text)]);
        };
        table.SelectionChanged+=(_,_)=> Count();
        void EndEdit() { table.CommitEdit(DataGridEditingUnit.Cell,true); table.CommitEdit(DataGridEditingUnit.Row,true); }
        void History(List<Change[]> from,List<Change[]> to, bool undo)
        {
            EndEdit();
            if(from.Count==0) return;
            var items=from[^1]; from.RemoveAt(from.Count-1); to.Add(items);
            foreach(var change in items) change.Row[change.Column]=undo?change.Before:change.After;
            table.Items.Refresh();
        }
        var search=new TextBox { Width=148, ToolTip="按对象名筛选" };
        void Filter()
        {
            EndEdit();
            table.ItemsSource = rows.Where(r=>(!selectedOnly||selected.Contains(r))&&r[0].Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToList();
            Count();
        }
        search.TextChanged+=(_,_)=>Filter();
        Button scope=null!;
        string Scope() => selectedOnly ? "范围 · 所选" : "范围 · 全场景";
        scope=Btn(Scope(),"切换所选对象和整个场景",()=>{selectedOnly=!selectedOnly;scope.Content=Scope();Filter();});
        scope.IsEnabled=selected.Count>0;
        int field=2;
        Button column=null!;
        column=Btn(Fields[field]+" ▾","批量写入列",()=>Menu(column, Fields.Select((s,i)=>
            (s,"",(Action)(()=>{field=i;column.Content=s+" ▾";}))).ToArray()));
        var value=new TextBox {Width=88};
        void Fill()
        {
            EndEdit();
            var changes=table.SelectedItems.Cast<Draft>().Where(r=>r[field]!=value.Text)
                .Select(r=>new Change(r,field,r[field],value.Text)).ToArray();
            Push(changes);
            foreach(var c in changes) c.Row[c.Column]=c.After;
            table.Items.Refresh();
        }
        var controls=Row(scope, Icon("search",Muted,16).Margin(8),search,Line(),column,value.Margin(4),
            Btn("填入选中行","按住 Ctrl 或 Shift 选择多行",Fill),Line(),count);
        var hint=Text("双击编辑单元格    ·    Ctrl / Shift 多选    ·    启用 1 或 0    ·    层 0 – 31    ·    变换使用局部坐标",Soft,11);
        var content=Below(Box(controls.Margin(12),Header,44),Below(Box(hint.Margin(14),Bg,30),table));
        Filter();
        return new(content,()=>rows.Any(r=>r.Changed)||table.CurrentCell.Column!=null&&table.CurrentCell.Column.GetCellContent(table.CurrentItem) is TextBox,
            _=>{
                EndEdit();
                var edits=rows.Where(r=>r.Changed).Select(r=>r.Prepare()).ToArray();
                if(edits.Length>0) apply(()=>{foreach(var edit in edits)edit();});
            },undo:()=>History(past,future,true),redo:()=>History(future,past,false));
    }
    sealed record Change(Draft Row,int Column,string Before,string After);
}
