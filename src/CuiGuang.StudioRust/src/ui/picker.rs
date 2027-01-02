use super::*;
use gpui::{Anchor, anchored, deferred, point};
use std::{collections::HashSet, path::PathBuf};

pub(super) const COMPONENTS: &[(&str, &str)] = &[
    ("物理/刚体", "Rigidbody"),
    ("物理/角色控制器", "CharacterController"),
    ("物理/水流", "WaterFlow"),
    ("物理/网格布料", "Cloth"),
    ("物理/柔性绳索", "Strand"),
    ("物理/悬挂摆动", "SuspendedMotion"),
    ("物理/水面漂浮", "WaterFloat"),
    ("渲染/透明水面倒影", "WaterReflection"),
    ("渲染/自发光与间接光", "Radiance"),
    ("物理/绳索", "Rope"),
    ("2D/精灵渲染器", "SpriteRenderer"),
    ("2D/瓦片地图", "Tilemap"),
    ("2D/刚体 2D", "Rigidbody2D"),
    ("2D/矩形碰撞体 2D", "BoxCollider2D"),
    ("2D/圆形碰撞体 2D", "CircleCollider2D"),
    ("玩法/导航连接", "NavLink"),
    ("物理/碰撞体/圆柱碰撞体", "CylinderCollider"),
    ("物理/碰撞体/凸包碰撞体", "ConvexHullCollider"),
    ("物理/碰撞体/静态网格碰撞体", "StaticMeshCollider"),
    ("物理/碰撞体/胶囊碰撞体", "CapsuleCollider"),
    ("物理/碰撞体/盒碰撞体", "BoxCollider"),
    ("物理/碰撞体/球碰撞体", "SphereCollider"),
    ("渲染/网格渲染器", "MeshRenderer"),
    ("渲染/摄像机", "Camera"),
    ("渲染/灯光/平行光", "DirectionalLight"),
    ("渲染/灯光/点光源", "Light"),
    ("渲染/灯光/聚光灯", "SpotLight"),
    ("渲染/镜头区域", "CameraZone"),
    ("渲染/第三人称相机", "ThirdPersonCamera"),
    ("渲染/跟随相机", "FollowCamera"),
    ("渲染/场景环境", "Environment"),
    ("渲染/昼夜天气", "Climate"),
    ("渲染/多级细节与虚拟几何", "LODGroup"),
    ("渲染/灯光/矩形面光源", "RectLight"),
    ("渲染/灯光/反射探针", "ReflectionProbe"),
    ("渲染/灯光/光照探针体积", "LightProbeVolume"),
    ("渲染/后处理体积", "PostProcessVolume"),
    ("渲染/贴花投影器", "DecalProjector"),
    ("渲染/分层材质", "LayeredMaterial"),
    ("渲染/大气/局部体积雾", "LocalFogVolume"),
    ("渲染/大气/天空大气与云", "SkyAtmosphere"),
    ("渲染/灯光/镜头光晕", "LensFlare"),
    ("渲染/自然/风场", "WindZone"),
    ("渲染/自然/三维气流域", "AirFlow"),
    ("渲染/自然/二维流场", "FluidField"),
    ("渲染/自然/流体交互", "FluidEmitter"),
    ("渲染/自然/LiveFlow/流体预设", "LiveFlowPreset"),
    ("渲染/自然/LiveFlow/流体笔刷", "LiveFlowBrush"),
    ("渲染/自然/LiveFlow/随流漂移", "LiveFlowDrift"),
    ("渲染/自然/天气联动", "WeatherDirector"),
    ("渲染/自然/网格距离场", "MeshDistanceField"),
    ("渲染/摄影机/电影镜头", "CineCamera"),
    ("渲染/自然/草地植被", "FoliagePatch"),
    ("渲染/自然/地形渲染器", "TerrainRenderer"),
    ("渲染/场景捕获", "SceneCapture"),
    ("渲染/渲染纹理显示", "CaptureDisplay"),
    ("渲染/物体高亮", "Highlight"),
    ("特效/线条渲染器", "LineRenderer"),
    ("特效/拖尾渲染器", "TrailRenderer"),
    ("特效/公告板", "Billboard"),
    ("2D/灯光 2D", "Light2D"),
    ("2D/投影遮挡体 2D", "ShadowCaster2D"),
    ("2D/精灵遮罩", "SpriteMask"),
    ("2D/像素完美相机", "PixelPerfectCamera"),
    ("2D/排序组", "SortingGroup2D"),
    ("渲染/材质节点图", "MaterialGraph"),
    ("动画/动画控制器", "Animator"),
    ("动画/时间轴与运镜", "Timeline"),
    ("动画/持续旋转", "Rotate"),
    ("动画/上下浮动", "Bob"),
    ("特效/粒子系统", "Particles"),
    ("音频与视频/音频源", "AudioSource"),
    ("音频与视频/视频播放器", "VideoPlayer"),
    ("UI/画布", "Canvas"),
    ("UI/画布组", "CanvasGroup"),
    ("UI/控件/TMP 文字", "Text"),
    ("UI/控件/图像", "Image"),
    ("UI/控件/原始图像", "RawImage"),
    ("UI/控件/按钮", "Button"),
    ("UI/控件/滑动条", "Slider"),
    ("UI/控件/滑动框", "ScrollView"),
    ("UI/控件/开关", "Toggle"),
    ("UI/控件/输入框", "InputField"),
    ("UI/布局/矩形变换", "RectTransform"),
    ("UI/布局/水平布局组", "HorizontalLayoutGroup"),
    ("UI/布局/垂直布局组", "VerticalLayoutGroup"),
    ("UI/布局/网格布局组", "GridLayoutGroup"),
    ("UI/布局/内容尺寸适配器", "ContentSizeFitter"),
    ("UI/布局/布局元素", "LayoutElement"),
    ("UI/事件/图形射线检测器", "GraphicRaycaster"),
    ("UI/事件/事件系统", "EventSystem"),
    ("UI/事件/独立输入模块", "StandaloneInputModule"),
    ("UI/界面元素", "HUD"),
    ("玩法/导航代理", "NavMeshAgent"),
    ("玩法/可拾取物", "Pickup"),
    ("玩法/事件逻辑", "VisualLogic"),
    ("联机/联机房间", "NetworkRoom"),
    ("联机/网络变换", "NetworkTransform"),
    ("联机/网络动画", "NetworkAnimator"),
];

#[derive(serde::Deserialize)]
pub struct Script {
    title: String,
    #[serde(rename = "className")]
    class_name: String,
    path: PathBuf,
}

struct Choice {
    path: String,
    search: String,
    command: Command,
}
enum Command {
    Category,
    BuiltIn(&'static str),
    Script(PathBuf, String),
    New,
}

impl Command {
    fn detail(&self) -> &str {
        match self {
            Self::BuiltIn(kind) => kind,
            Self::Script(_, class) => class,
            _ => "",
        }
    }
}

impl Choice {
    fn parts(&self) -> (&str, &str) {
        self.path.rsplit_once('/').unwrap_or(("", &self.path))
    }

    fn symbol(&self) -> (&'static str, u32) {
        match self.command {
            Command::Script(..) => return ("script", GREEN),
            Command::New => return ("plus", GREEN),
            _ => {}
        }
        let name = match self.path.split('/').next().unwrap_or("") {
            "物理" => "wire",
            "渲染" => "light",
            "动画" => "play",
            "特效" => "sphere",
            "音频与视频" => "audio",
            "UI" => "grid",
            "玩法" => "game",
            _ => return ("folder", GOLD),
        };
        (name, BLUE)
    }
}

#[derive(Default)]
pub struct Picker {
    entries: Vec<Choice>,
    shown: Vec<usize>,
    folder: String,
    searching: bool,
    selected: usize,
    scroll: UniformListScrollHandle,
}
impl Picker {
    pub fn new(scripts: Vec<Script>) -> Self {
        let mut picker = Self::default();
        let mut folders = HashSet::new();
        // Emit each folder at its first occurrence, keeping the catalog's script order.
        let mut insert = |path: &str, command: Command| {
            let path = path
                .split('/')
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .collect::<Vec<_>>()
                .join("/");
            if path.is_empty() {
                return;
            }
            for (i, _) in path.match_indices('/') {
                let folder = &path[..i];
                if folders.insert(folder.to_owned()) {
                    picker.entries.push(Choice {
                        path: folder.into(),
                        search: String::new(),
                        command: Command::Category,
                    });
                }
            }
            let alias = match command {
                Command::BuiltIn("Light") => "pointlight",
                Command::BuiltIn("Particles") => "particlesystem",
                Command::BuiltIn("Environment") => SKY_SEARCH_TERMS,
                Command::BuiltIn("Climate") => "weather rain snow thunderstorm fog 雨 雪 雷 雾",
                Command::BuiltIn("LODGroup") => "virtualgeometry virtualized geometry nanite 高面数 分簇 像素误差",
                Command::BuiltIn("WaterFlow") => "waves 海浪 浪花",
                Command::BuiltIn("AirFlow") => "wind 风场 空气 气流模拟",
                Command::BuiltIn("FluidField") => "fluid 流体模拟 水面 烟雾 火焰 染料 轨迹",
                Command::BuiltIn("FluidEmitter") => "fluid 流场 发射器 注入源 障碍物",
                Command::BuiltIn("WeatherDirector") => "weather 天气 云影 雨 雾 湿度",
                Command::BuiltIn("CineCamera") => "camera 电影 相机 摄影机 跟焦 光圈 曝光",
                Command::BuiltIn("Text") => "tmptext 文本",
                Command::BuiltIn("ScrollView") => "滚动视图 滚动框",
                Command::BuiltIn("ContentSizeFitter") => "自适应大小",
                Command::New => "new script",
                _ => "",
            };
            picker.entries.push(Choice {
                search: format!("{path} {} {alias}", command.detail()).to_lowercase(),
                path,
                command,
            });
        };
        for &(path, kind) in COMPONENTS {
            insert(path, Command::BuiltIn(kind));
        }
        for script in scripts {
            insert(
                &script.title,
                Command::Script(script.path, script.class_name),
            );
        }
        insert("新建并挂载 C# 脚本…", Command::New);
        picker.filter("");
        picker
    }
    pub fn filter(&mut self, text: &str) {
        let query = text.trim().to_lowercase();
        self.searching = !query.is_empty();
        let terms = query.split_whitespace().collect::<Vec<_>>();
        self.shown = self
            .entries
            .iter()
            .enumerate()
            .filter_map(|(i, item)| {
                let visible = if self.searching {
                    terms.iter().all(|&s| item.search.contains(s))
                } else {
                    item.parts().0 == self.folder
                };
                visible.then_some(i)
            })
            .collect();
        self.selected = 0;
        self.scroll = UniformListScrollHandle::new();
    }
    pub fn enter(&mut self) {
        if let Some(&i) = self.shown.get(self.selected)
            && matches!(self.entries[i].command, Command::Category)
        {
            self.folder.clone_from(&self.entries[i].path);
            self.filter("");
        }
    }
    pub fn back(&mut self) {
        if self.folder.is_empty() || self.searching {
            return;
        }
        let previous = std::mem::take(&mut self.folder);
        if let Some((parent, _)) = previous.rsplit_once('/') {
            self.folder = parent.into();
        }
        self.filter("");
        if let Some(slot) = self.shown.iter().position(|&i| {
            matches!(self.entries[i].command, Command::Category) && self.entries[i].path == previous
        }) {
            self.selected = slot;
            self.scroll.scroll_to_item(slot, ScrollStrategy::Nearest);
        }
    }
    pub fn navigate(&mut self, down: bool) {
        if self.shown.is_empty() {
            return;
        }
        self.selected = if down {
            (self.selected + 1) % self.shown.len()
        } else {
            self.selected.checked_sub(1).unwrap_or(self.shown.len() - 1)
        };
        self.scroll
            .scroll_to_item(self.selected, ScrollStrategy::Nearest);
    }
}

impl Studio {
    pub fn open_component_picker(&mut self) {
        self.dismiss_media();
        self.session.selected_asset = None;
        self.wide = false;
        self.session.picker = Picker::default();
        self.begin_text(Field::Component, String::new());
        self.request(json!({"op":"componentMenu"}));
    }

    pub fn dismiss_component_picker(&mut self, window: &mut Window, cx: &mut Context<Self>) {
        if self.editing(Field::Component) {
            self.session.text = None;
            window.notify_text_input_changed(&self.focus);
            cx.notify();
        }
    }

    pub fn pick_component(&mut self, index: Option<usize>) {
        if self.session.busy || self.session.playing || self.loading || self.saving {
            return;
        }
        let p = &mut self.session.picker;
        let slot = index.unwrap_or(p.selected);
        let Some(&i) = p.shown.get(slot) else {
            return;
        };
        let id = self.doc.id;
        let data = match &p.entries[i].command {
            Command::Category => {
                p.selected = slot;
                p.enter();
                return;
            }
            Command::Script(path, class_name) => {
                json!({"op":"attachScript","id":id,"ids":self.doc.ids(),"path":path,"className":class_name})
            }
            Command::BuiltIn(kind) => {
                json!({"op":"addComponent","id":id,"ids":self.doc.ids(),"type":kind})
            }
            Command::New => {
                self.session.text = None;
                self.begin_asset(project::NewAsset::ScriptAttach);
                return;
            }
        };
        self.session.text = None;
        self.request(data);
    }
    pub(super) fn component_picker(&self, cx: &mut Context<Self>) -> impl IntoElement + use<> {
        let button = self.session.component_button.get();
        let inspector = self.inspector.bounds();
        // The shortcut also works when the button is scrolled out of view.
        let target = if inspector.intersects(&button) {
            button
        } else {
            Bounds::new(inspector.top_center(), size(px(0.), px(0.)))
        };
        // Keep the popup clear of the native viewport, even with a narrow inspector.
        let width = (self.session.right - 16.).min(300.);
        let picker = &self.session.picker;
        let count = picker.shown.len();
        let searching = picker.searching;
        let at_root = !searching && picker.folder.is_empty();
        let name = if self.doc.group.is_empty() { self.doc.nodes[self.doc.id].name.clone() }
            else { format!("所选 {} 个对象", self.doc.group.len()) };
        let probe = checks::picker_probe(self, cx);
        let popup = column()
            .w(px(width))
            .h(px(342.))
            .flex_none()
            .occlude()
            .on_mouse_down_out(cx.listener(|s, _, w, cx| {
                s.dismiss_component_picker(w, cx);
            }))
            .rounded(px(5.))
            .shadow_lg()
            .border_1()
            .border_color(rgb(0x565d66))
            .overflow_hidden()
            .bg(rgb(PANEL))
            .when_some(probe, |p, entity| {
                p.on_children_prepainted(move |children, w, _| {
                    checks::check_picker(entity.clone(), children[1], w);
                })
            })
            .child(
                row()
                    .flex_none()
                    .h(px(28.))
                    .bg(rgb(HEAD))
                    .px_2()
                    .gap_2()
                    .when(at_root, |bar| {
                        bar.child(heading("props", "添加组件"))
                            .child(label(name, MUTED).min_w_0().truncate().flex_1())
                    })
                    .when(!at_root, |bar| {
                        let title = if searching {
                            "搜索结果".to_owned()
                        } else {
                            picker.folder.replace('/', "  /  ")
                        };
                        bar.child(
                            row()
                                .flex_1()
                                .min_w_0()
                                .h_full()
                                .gap_2()
                                .cursor_pointer()
                                .hover(|b| b.bg(rgb(HOVER)))
                                .child(icon("back", TEXT, 16.))
                                .child(
                                    label(title, TEXT)
                                        .min_w_0()
                                        .truncate()
                                        .font_weight(FontWeight::SEMIBOLD),
                                )
                                .on_mouse_down(
                                    MouseButton::Left,
                                    cx.listener(|s, _, w, cx| {
                                        if s.session.picker.searching {
                                            s.begin_text(Field::Component, String::new());
                                            s.filter_components();
                                            w.notify_text_input_changed(&s.focus);
                                        } else {
                                            s.session.picker.back();
                                        }
                                        cx.notify();
                                    }),
                                ),
                        )
                    })
                    .child(
                        row()
                            .size(px(20.))
                            .justify_center()
                            .cursor_pointer()
                            .rounded(px(3.))
                            .hover(|b| b.bg(rgb(HOVER)))
                            .child(icon("close", SOFT, 14.))
                            .on_mouse_down(
                                MouseButton::Left,
                                cx.listener(|s, _, w, cx| {
                                    s.dismiss_component_picker(w, cx);
                                }),
                            ),
                    ),
            )
            .child(
                row()
                    .m(px(6.))
                    .h(px(26.))
                    .px_1()
                    .flex_none()
                    .cursor_text()
                    .bg(rgb(BLACK))
                    .border_1()
                    .border_color(rgb(ACTIVE))
                    .rounded(px(4.))
                    .child(icon("search", ACTIVE, 14.))
                    .child(self.editor_field(cx))
                    .child(label(count.to_string(), MUTED)),
            )
            .when(count == 0, |p| {
                let message = if self.session.busy {
                    "正在读取组件…"
                } else {
                    "未找到匹配的组件或脚本"
                };
                p.child(label(message, SOFT).p_3())
            })
            .child(
                div().flex_1().min_h_0().overflow_hidden().child(
                    gpui::uniform_list(
                        "component-options",
                        count,
                        cx.processor(move |s, range: std::ops::Range<usize>, _, cx| {
                            let picker = &s.session.picker;
                            range
                                .map(|slot| {
                                    let choice = &picker.entries[picker.shown[slot]];
                                    let (folder, title) = choice.parts();
                                    let category = matches!(choice.command, Command::Category);
                                    let (symbol, color) = choice.symbol();
                                    let detail = choice.command.detail();
                                    row()
                                        .w_full()
                                        .h(px(if searching { 38. } else { 26. }))
                                        .px_2()
                                        .gap_2()
                                        .cursor_pointer()
                                        .when(picker.selected == slot, |row| row.bg(rgb(CURRENT)))
                                        .hover(|row| row.bg(rgb(HOVER)))
                                        .child(icon(symbol, color, 15.))
                                        .child(
                                            column()
                                                .min_w_0()
                                                .flex_1()
                                                .child(label(title, TEXT).truncate())
                                                .when(searching && !folder.is_empty(), |c| {
                                                    c.child(
                                                        label(folder.replace('/', " / "), MUTED)
                                                            .text_size(px(11.))
                                                            .truncate(),
                                                    )
                                                }),
                                        )
                                        .when(category, |r| r.child(icon("right", SOFT, 14.)))
                                        .when(!detail.is_empty(), |r| {
                                            r.child(
                                                label(detail, SOFT)
                                                    .text_size(px(11.))
                                                    .max_w(px(width * 0.44))
                                                    .truncate(),
                                            )
                                        })
                                        .on_mouse_down(
                                            MouseButton::Left,
                                            cx.listener(move |s, _, _, cx| {
                                                s.pick_component(Some(slot));
                                                cx.notify();
                                            }),
                                        )
                                })
                                .collect::<Vec<_>>()
                        }),
                    )
                    .size_full()
                    .track_scroll(&self.session.picker.scroll),
                ),
            )
            .child(
                row().h(px(24.)).bg(rgb(HEAD)).px_2().flex_none().child(
                    label(
                        if searching {
                            "↑ ↓ 选择    Enter 添加    Esc 关闭"
                        } else {
                            "← 返回    → 展开    ↑ ↓ 选择    Enter 确认"
                        },
                        SOFT,
                    )
                    .text_size(px(11.)),
                ),
            );
        deferred(
            anchored()
                .anchor(Anchor::TopCenter)
                .attach(target, Anchor::BottomCenter)
                .offset(point(px(0.), px(4.)))
                .child(popup),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn select(p: &mut Picker, title: &str) {
        p.selected = p
            .shown
            .iter()
            .position(|&i| p.entries[i].parts().1 == title)
            .unwrap_or_else(|| panic!("Missing {title} in {}", p.folder));
    }

    #[test]
    fn all_builtins_reachable_by_category() {
        let mut p = Picker::new(vec![]);
        let mut types = HashSet::new();
        for &(path, kind) in COMPONENTS {
            assert!(types.insert(kind));
            let (folder, leaf) = path.rsplit_once('/').unwrap();
            for name in folder.split('/') {
                select(&mut p, name);
                p.enter();
            }
            assert_eq!(p.folder, folder);
            select(&mut p, leaf);
            assert_eq!(p.entries[p.shown[p.selected]].command.detail(), kind);
            for name in folder.rsplit('/') {
                p.back();
                assert_eq!(p.entries[p.shown[p.selected]].parts().1, name);
            }
            assert!(p.folder.is_empty());
        }
    }

    #[test]
    fn custom_paths_share_folders_and_preserve_script_order_and_identity() {
        let script = |title: &str, class: &str| Script {
            title: title.into(),
            class_name: class.into(),
            path: "Shared.cs".into(),
        };
        let mut p = Picker::new(vec![
            script(" UI /控件//角色/移动 ", "B.Hero"),
            script("UI/控件/角色/移动", "A.Hero"),
            script("角色/移动", "C.Hero"),
            script("直接添加", "Demo.Root"),
            script(" / ", "Hidden"),
        ]);
        select(&mut p, "直接添加");
        assert_eq!(p.entries[p.shown[p.selected]].command.detail(), "Demo.Root");
        for name in ["UI", "控件", "角色"] {
            assert_eq!(
                p.shown
                    .iter()
                    .filter(|&&i| p.entries[i].parts().1 == name)
                    .count(),
                1
            );
            select(&mut p, name);
            p.enter();
        }
        let classes = p
            .shown
            .iter()
            .map(|&i| p.entries[i].command.detail())
            .collect::<Vec<_>>();
        assert_eq!(classes, ["B.Hero", "A.Hero"]);
        p.filter("Hidden");
        assert!(p.shown.is_empty());
        p.filter("UI 角色 Hero");
        assert_eq!(p.shown.len(), 2);
    }

    #[test]
    fn search_across_categories_and_return_to_last_folder() {
        let mut p = Picker::new(vec![]);
        select(&mut p, "物理");
        p.enter();
        p.filter("UI raw image");
        assert_eq!(p.shown.len(), 1);
        assert_eq!(p.entries[p.shown[0]].command.detail(), "RawImage");
        p.filter("UI");
        assert!(
            p.shown
                .iter()
                .all(|&i| !matches!(p.entries[i].command, Command::Category))
        );
        p.filter("");
        assert_eq!(p.folder, "物理");
        assert!(p.shown.iter().all(|&i| p.entries[i].parts().0 == "物理"));
        p.navigate(false);
        assert_eq!(p.selected, p.shown.len() - 1);
        p.navigate(true);
        assert_eq!(p.selected, 0);
    }

    #[test]
    fn search_handles_order_namespaces_and_empty_results() {
        let mut p = Picker::new(vec![Script {
            title: "角色/移动".into(),
            class_name: "Demo.HeroMove".into(),
            path: "Hero.cs".into(),
        }]);
        p.filter("角色 HERO");
        assert_eq!(p.shown.len(), 1);
        p.filter("rigidbody");
        let mut bodies: Vec<_> = p.shown.iter().map(|&i| p.entries[i].command.detail()).collect();
        bodies.sort_unstable();
        assert_eq!(bodies, ["Rigidbody", "Rigidbody2D"]);
        for name in ["ThirdPersonCamera", "CameraZone", "Rope", "CapsuleCollider"] {
            p.filter(name);
            assert!(p.shown.iter().any(|&i| p.entries[i].command.detail() == name));
        }
        for (query, kind) in [
            ("TMP 文字", "Text"),
            ("UI 文本", "Text"),
            ("滑动框", "ScrollView"),
            ("UI 滑动条", "Slider"),
            ("UI 自适应大小", "ContentSizeFitter"),
            ("布局元素", "LayoutElement"),
            ("布局 网格", "GridLayoutGroup"),
            ("天气", "Climate"),
            ("雾", "Climate"),
            ("Thunderstorm", "Climate"),
            ("天空盒", "Environment"),
            ("HDRI", "Environment"),
            ("skybox", "Environment"),
            ("虚拟几何", "LODGroup"),
            ("Nanite", "LODGroup"),
            ("海浪", "WaterFlow"),
            ("空气", "AirFlow"),
            ("流体模拟", "FluidField"),
            ("流场 障碍物", "FluidEmitter"),
            ("流体预设", "LiveFlowPreset"),
            ("流体笔刷", "LiveFlowBrush"),
            ("随流漂移", "LiveFlowDrift"),
            ("liveflowpreset", "LiveFlowPreset"),
            ("LiveFlowBrush", "LiveFlowBrush"),
            ("LIVEFLOWDRIFT", "LiveFlowDrift"),
        ] {
            p.filter(query);
            assert!(p.shown.iter().any(|&i| p.entries[i].command.detail() == kind));
        }
        p.filter("zz_no_result");
        p.navigate(false);
        assert!(p.shown.is_empty());
    }
}
