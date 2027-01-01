using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    EditorPage EditPrefab(ProjectAsset item)
    {
        var prefab = PrefabAsset.Load(item);
        if (prefab.Root.UiClass != null || prefab.Root.Components.Any(c => c is RectTransformComponent or CanvasComponent))
            return new UiPrefabDesigner(prefab, project, () => scripts).Page();
        var current = prefab.Root;
        var tree = new StackPanel { Width = 225 };
        var fields = new StackPanel { Width = 265 };
        var preview = InspectGeometry(() => (prefab.Tree, prefab.Root), out var draw);
        var undo = new List<(PrefabAsset Prefab, int Index, int State)>();
        var redo = new List<(PrefabAsset Prefab, int Index, int State)>();
        int saved = 0, state = 0, serial = 0;
        (PrefabAsset, int, int) Snapshot() => (prefab.Clone(), prefab.Tree.Objects.IndexOf(current), state);
        void Edit(Action change)
        {
            undo.Add(Snapshot()); redo.Clear();
            if (undo.Count > 40) undo.RemoveAt(0);
            change(); state = ++serial; Rebuild();
        }
        void Step(bool forward)
        {
            var from = forward ? redo : undo;
            if (from.Count == 0) return;
            (forward ? undo : redo).Add(Snapshot());
            var old = from[^1]; from.RemoveAt(from.Count - 1);
            prefab = old.Prefab; state = old.State; current = prefab.Tree.Objects[old.Index]; Rebuild();
        }
        void Rebuild()
        {
            tree.Children.Clear(); fields.Children.Clear();
            tree.Children.Add(Caption("tree", "预制体层级", Accent).Margin(10,14));
            void Branch(GameObject obj, int depth)
            {
                var name = Text(obj.Name, obj.Enabled ? Fg : Muted);
                var button = Btn(Docked(Icon(ObjectIcon(obj).key).Margin(6), null, name), obj.Name, () => { current = obj; Rebuild(); });
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch; Highlight(button, obj == current);
                tree.Children.Add(button.Margin(Math.Min(110, 4 + depth * 14), 1, 6));
                foreach (var child in prefab.Tree.ChildrenOf(obj)) Branch(child, depth + 1);
            }
            Branch(prefab.Root, 0);
            var obj = current;
            var add = Btn("添加子对象", "", () => Edit(() =>
            {
                var child = World.Primitive("立方体"); child.Position = new(0,1,0);
                prefab.Tree.Objects.Add(child); prefab.Tree.Reparent(child, obj, false); current = child;
            }));
            var remove = Btn("删除分支", "", () => Edit(() =>
            {
                current = obj.Parent!; prefab.Tree.RemoveTree(obj);
            }));
            remove.IsEnabled = obj != prefab.Root;
            tree.Children.Add(Row(add, remove).Margin(8, 12));
            fields.Children.Add(Caption("sliders", "对象属性", Accent).Margin(0, 13));
            var field = new TextBox { Text = obj.Name };
            Commit(field, v => { if (!string.IsNullOrEmpty(v)) Edit(() => obj.Name = v); });
            Property(fields, "名称", field);
            Property(fields, "启用", Tick(obj.Enabled, () => Edit(() => obj.Enabled = !obj.Enabled)));
            void VectorField(string title, System.Numerics.Vector3 value, Action<System.Numerics.Vector3> change)
            {
                fields.Children.Add(Text(title, Soft).Margin(0, 12, 0, 4));
                var inputs = Row();
                for (int i = 0; i < 3; ++i)
                {
                    int axis = i;
                    var input = new TextBox { Width = 65, Text = Format(value[i]) };
                    inputs.Children.Add(Text("XYZ"[axis].ToString(), Accent, 11).Margin(4));
                    inputs.Children.Add(input);
                    Commit(input, s =>
                    {
                        if (!float.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out float number) || !float.IsFinite(number))
                        { input.Text = Format(value[axis]); return; }
                        value[axis] = number;
                        Edit(() => change(value));
                    });
                }
                fields.Children.Add(inputs);
            }
            if (obj != prefab.Root) VectorField("局部位置", obj.Position, v => obj.Position = v);
            else fields.Children.Add(Text("根对象位置由场景实例决定", Muted, 11).Margin(0, 9));
            VectorField("旋转", obj.Rotation, v => obj.Rotation = v);
            VectorField("缩放", obj.Scale, v => obj.Scale = v);
            fields.Children.Add(Text("组件", Soft).Margin(0, 18, 0, 4));
            foreach (var component in obj.Components)
            {
                var label = components.FirstOrDefault(e => e.Kind == component.GetType()).Label ?? component.GetType().Name;
                Property(fields, label, Tick(component.Enabled, () => Edit(() => component.Enabled = !component.Enabled)));
            }
            fields.Children.Add(Btn("添加旋转组件", "", () => Edit(() => obj.Add(new RotateComponent()))).Margin(0, 6));
            draw();
        }
        Rebuild();
        var content = Docked(Box(Scroll(tree), Header), Box(Scroll(fields.Margin(14)), Header), Box(preview, Dark));
        return new(content, () => state != saved, path =>
        {
            PrefabAsset.Save(prefab.Tree, prefab.Root, path);
            saved = state;
        }, undo: () => Step(false), redo: () => Step(true));
    }
}
