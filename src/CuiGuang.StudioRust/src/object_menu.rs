//! The toolbar and hierarchy share one catalog. A blank area always targets
//! the scene root. Only UI controls consult the toolbar's current selection.
use super::*;
use native_menu::{Item, Item::*, command};
use project::NewAsset;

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
                command("选择平行光", Action::Create("sun")),
            ],
        ),
        Group("特效", vec![create("粒子系统", "particles")]),
        Group("音频", vec![create("音频源", "audio")]),
        Group("视频", vec![create("视频播放器", "video")]),
        Group(
            "UI",
            vec![
                widget("文本", "text"),
                widget("TMP 文字", "tmpText"),
                widget("图像", "image"),
                widget("原始图像", "rawImage"),
                Separator,
                widget("按钮", "button"),
                widget("开关", "toggle"),
                widget("滑动条", "slider"),
                widget("输入框", "inputField"),
                widget("面板", "panel"),
                Separator,
                create("画布", "canvas"),
                create("摄像机画布", "cameraCanvas"),
                create("世界空间画布", "worldCanvas"),
                command("事件系统", Action::Create("eventSystem")),
            ],
        ),
        command("选择主摄像机", Action::Create("camera")),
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
    fn native_submenus_preserve_creation_target() {
        for origin in [Menu::Root, Menu::Create, Menu::Context] {
            let mut actions = Vec::new();
            let menu = native_menu::build_menu(&items(origin), &mut actions).unwrap();
            unsafe {
                DestroyMenu(menu);
            }
            for key in [
                "cube",
                "circle",
                "canvas",
                "cameraCanvas",
                "worldCanvas",
                "light",
                "particles",
                "audio",
                "video",
                "button",
                "text",
                "tmpText",
                "inputField",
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
                        && matches!(key, "button" | "text" | "tmpText" | "inputField");
                assert_eq!(children, [expected], "{key}");
            }
        }
    }
}
