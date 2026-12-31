//! The toolbar and hierarchy share one catalog. A blank area always targets
//! the scene root. Only UI controls consult the toolbar's current selection.
use super::*;
use native_menu::{Item, Item::*, command};
use project::NewAsset;

pub fn layers(doc: &Document, playing: bool) -> Vec<Item> {
    let selected = doc.selected_layer();
    let mut used = [false; 32];
    for node in &doc.nodes {
        if node.parent != -2 && node.layer < 32 {
            used[usize::from(node.layer)] = true;
        }
    }
    let mut rows = Vec::new();
    let mut unnamed = Vec::new();
    let mut more = Vec::new();
    for layer in 0..32 {
        let action = Action::SetLayer(layer);
        let item = if selected == Some(layer) { Checked } else { Command };
        if let Some(name) = doc.layer_name(layer) {
            // Win32 uses ampersands for mnemonics and aligns text after a tab to the right.
            rows.push(item(format!("{}\t{layer}", name.replace('&', "&&")), action));
        } else {
            let group = if used[usize::from(layer)] { &mut unnamed } else { &mut more };
            group.push(item(format!("未命名层 {layer}"), action));
        }
    }
    rows.extend(unnamed);
    if !more.is_empty() {
        rows.push(Group("更多层", more));
    }
    if !playing && !doc.project_root.as_os_str().is_empty() {
        rows.push(Separator);
        rows.push(command("添加层…", Action::Dialog(commands::DialogPage::Layers)));
    }
    rows
}

pub fn items(menu: Menu) -> Vec<Item> {
    let child = matches!(menu, Menu::Context);
    let create = |name: &str, shape| {
        command(
            name,
            if child {
                Action::CreateChild(shape)
            } else {
                Action::Create(shape)
            },
        )
    };
    let widget = |name: &str, shape| {
        command(
            name,
            if matches!(menu, Menu::Root) {
                Action::Create(shape)
            } else {
                Action::CreateChild(shape)
            },
        )
    };
    let mut rows = Vec::new();
    rows.push(Group("贴面放置", vec![
        command("立方体", Action::Place("cube")),
        command("球体", Action::Place("sphere")),
        command("平面", Action::Place("plane")),
        command("圆柱体", Action::Place("cylinder")),
        command("胶囊体", Action::Place("capsule")),
        command("点光源", Action::Place("light")),
        command("聚光灯", Action::Place("spotLight")),
        command("平行光", Action::Place("sun")),
        command("摄像机", Action::Place("camera")),
        command("粒子系统", Action::Place("particles")),
        command("空对象", Action::Place("empty")),
    ]));
    if child {
        rows.push(command("临时隐藏所选\tH", Action::Hide));
        rows.push(command("隔离或恢复所选\tI", Action::Isolate));
    }
    rows.push(command("显示全部\tShift+H", Action::ShowAll));
    rows.push(Separator);
    if child {
        rows.extend([
            command("复制\tCtrl+C", Action::Copy),
            command("粘贴\tCtrl+V", Action::Paste),
            command("创建副本\tCtrl+D", Action::Duplicate),
            command("重命名\tF2", Action::Rename),
            command("删除\tDelete", Action::Delete),
            Separator,
        ]);
    }
    if !child {
        rows.push(create("创建空对象\tCtrl+Shift+N", "empty"));
    }
    if !matches!(menu, Menu::Root) {
        rows.push(command(
            "创建空子对象\tCtrl+Alt+N",
            Action::CreateChild("empty"),
        ));
    }
    rows.extend([
        Separator,
        Group(
            "3D 对象",
            vec![
                create("立方体", "cube"),
                create("球体", "sphere"),
                create("胶囊体", "capsule"),
                create("圆柱体", "cylinder"),
                create("平面", "plane"),
                create("四边形", "quad"),
                create("水流", "water"),
            ],
        ),
        Group(
            "2D 对象",
            vec![Group(
                "精灵",
                vec![
                    create("方形", "square"),
                    create("圆形", "circle"),
                    create("三角形", "triangle"),
                    create("六边形", "hexagon"),
                ],
            )],
        ),
        Group(
            "光照",
            vec![
                create("点光源", "light"),
                create("聚光灯", "spotLight"),
                Separator,
                create("平行光", "sun"),
            ],
        ),
        Group("特效", vec![create("粒子系统", "particles")]),
        Group("音频", vec![create("音频源", "audio")]),
        Group("视频", vec![create("视频播放器", "video")]),
        Group(
            "UI",
            vec![
                widget("TMP 文字", "tmpText"),
                widget("图像", "image"),
                widget("原始图像", "rawImage"),
                Separator,
                widget("按钮", "button"),
                widget("开关", "toggle"),
                widget("滑动条", "slider"),
                widget("滑动框", "scrollView"),
                widget("输入框", "inputField"),
                widget("面板", "panel"),
                Group(
                    "布局",
                    vec![
                        widget("水平布局组", "horizontalLayoutGroup"),
                        widget("垂直布局组", "verticalLayoutGroup"),
                        widget("网格布局组", "gridLayoutGroup"),
                    ],
                ),
                Separator,
                create("画布", "canvas"),
                create("摄像机画布", "cameraCanvas"),
                create("世界空间画布", "worldCanvas"),
                command("事件系统", Action::Create("eventSystem")),
            ],
        ),
        create("摄像机", "camera"),
    ]);
    if !matches!(menu, Menu::Root) {
        rows.extend([
            Separator,
            command("添加组件…\tCtrl+Shift+A", Action::Menu(Menu::Components)),
            command("聚焦选中对象\tF", Action::Focus),
            command("对齐主摄像机到视口\tCtrl+Shift+F", Action::Align),
            command("移到根层级", Action::Unparent),
            Group(
                "选中对象",
                vec![
                    command("保存为预制体…", Action::CreateAsset(NewAsset::Prefab)),
                    command("生成 UI 绑定脚本…", Action::CreateAsset(NewAsset::Bindings)),
                ],
            ),
        ]);
    }
    rows
}

impl Studio {
    pub(super) fn object_context(
        &mut self,
        hit: Option<usize>,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) {
        if self.loading || self.saving || self.session.busy {
            return;
        }
        let menu = if let Some(id) = hit {
            if id >= self.doc.nodes.len() {
                return;
            }
            if self.doc.group.contains(&id) {
                self.doc.id = id;
                self.sync_selection();
            } else {
                self.select(id);
            }
            self.reveal();
            Menu::Context
        } else {
            Menu::Root
        };
        self.act(Action::Menu(menu), w, cx);
        cx.notify();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn layer_menu_keeps_ids_and_only_edits_project_settings_outside_play() {
        let mut doc = Document::default();
        doc.project_root = "Project".into();
        doc.layer_labels = vec!["0 · Default".into(), "1".into(), "2 · A&B".into()];
        for layer in [7, 2] {
            doc.nodes.push(serde_json::from_value(json!({
                "layer":layer,"name":"","source":"","parent":-1,"meshes":0,"triangles":0,
                "components":[],"enabled":true,"values":[0,0,0,0,0,0,1,1,1]
            })).unwrap());
        }
        let menu = layers(&doc, false);
        assert!(matches!(&menu[1], Command(name, Action::SetLayer(2)) if name == "A&&B\t2"));
        assert!(matches!(&menu[2], Checked(_, Action::SetLayer(7))));
        assert!(matches!(&menu[3], Group(_, more) if more.len() == 29
            && matches!(more.last(), Some(Command(_, Action::SetLayer(31))))));
        assert!(matches!(menu.last(), Some(Command(_, Action::Dialog(commands::DialogPage::Layers)))));
        doc.group.extend([0, 1]);
        assert!(layers(&doc, true).iter().all(|item| !matches!(item, Checked(..) | Command(_, Action::Dialog(_)))));
        doc.project_root.clear();
        assert!(matches!(layers(&doc, false).last(), Some(Group(..))));
    }

    #[test]
    fn native_submenus_preserve_creation_target() {
        for origin in [Menu::Root, Menu::Create, Menu::Context] {
            let mut actions = Vec::new();
            let menu = native_menu::build_menu(&items(origin), &mut actions).unwrap();
            unsafe {
                DestroyMenu(menu);
            }
            assert!(!actions.iter().any(|action| matches!(
                action, Action::Create("text") | Action::CreateChild("text")
            )));
            for key in [
                "cube",
                "water",
                "circle",
                "canvas",
                "camera",
                "sun",
                "cameraCanvas",
                "worldCanvas",
                "light",
                "particles",
                "audio",
                "video",
                "button",
                "tmpText",
                "scrollView",
                "inputField",
                "horizontalLayoutGroup",
                "verticalLayoutGroup",
                "gridLayoutGroup",
            ] {
                let children: Vec<_> = actions
                    .iter()
                    .filter_map(|cmd| match *cmd {
                        Action::Create(k) if k == key => Some(false),
                        Action::CreateChild(k) if k == key => Some(true),
                        _ => None,
                    })
                    .collect();
                let expected = matches!(origin, Menu::Context)
                    || matches!(origin, Menu::Create)
                        && matches!(key, "button" | "tmpText" | "scrollView" | "inputField"
                            | "horizontalLayoutGroup" | "verticalLayoutGroup" | "gridLayoutGroup");
                assert_eq!(children, [expected], "{key}");
            }
        }
    }
}
