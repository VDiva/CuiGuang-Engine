use super::*;
use native_menu::Item;

#[derive(Clone, Copy, Debug, Default, PartialEq, serde::Serialize)]
pub enum Mode {
    #[default]
    Lit,
    Wire,
    Unlit,
    WorldNormal,
    Roughness,
    Metallic,
    MaterialOcclusion,
    Emissive,
    ShadowCascades,
    ProbeInfluence,
    LightOverlap,
    TransparentLayers,
    ReflectionHits,
    MotionVectors,
    TemporalHistory,
    ReactiveMask,
}

impl Mode {
    pub fn title(self) -> &'static str {
        match self {
            Self::Lit => "光照",
            Self::Wire => "线框",
            Self::Unlit => "无光照",
            Self::WorldNormal => "世界法线",
            Self::Roughness => "粗糙度",
            Self::Metallic => "金属度",
            Self::MaterialOcclusion => "材质环境遮蔽",
            Self::Emissive => "自发光",
            Self::ShadowCascades => "阴影级联",
            Self::ProbeInfluence => "局部探针光照",
            Self::LightOverlap => "局部灯光重叠",
            Self::TransparentLayers => "透明网格叠层",
            Self::ReflectionHits => "屏幕反射可信度",
            Self::MotionVectors => "运动矢量",
            Self::TemporalHistory => "时序历史权重",
            Self::ReactiveMask => "时间抗锯齿响应",
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub enum Flag {
    Clean,
    Icons,
    Orientation,
    Handles,
    Shadows,
    Ui,
    Safe,
}

#[derive(Clone, Copy, Debug)]
pub enum Command {
    Direction(&'static str),
    Camera(usize),
    Fov(u16),
    Back,
    Shading(Mode),
    Performance(u8),
    Toggle(Flag),
    Grid(u8),
    Aspect(f32),
    ClearGuides,
    ResetDisplay,
}

#[derive(Clone, Copy, Debug, Default, serde::Serialize)]
pub struct Display {
    pub mode: Mode,
    pub clean: bool,
    hide_icons: bool,
    hide_orientation: bool,
    hide_handles: bool,
    hide_shadows: bool,
    performance: u8,
    hide_ui: bool,
    safe: bool,
    guide: u8,
    aspect: f32,
}

const VIEWS: [(&str, &str); 7] = [
    ("透视", "perspective"),
    ("顶视", "top"),
    ("底视", "bottom"),
    ("前视", "front"),
    ("后视", "back"),
    ("左视", "left"),
    ("右视", "right"),
];

pub fn view_title(s: &Session) -> &'static str {
    if !s.ortho {
        return "透视";
    }
    VIEWS[1..]
        .iter()
        .find(|(name, _)| *name == s.views.info.names[0])
        .map_or("正交", |(name, _)| *name)
}

pub fn shortcut(key: &str, alt: bool, shift: bool) -> Option<Command> {
    match (alt, shift, key) {
        (true, false, "1") => Some(Command::Shading(Mode::Lit)),
        (true, false, "2") => Some(Command::Shading(Mode::Wire)),
        (true, false, "3") => Some(Command::Shading(Mode::Unlit)),
        (false, true, "g") => Some(Command::Toggle(Flag::Clean)),
        _ => None,
    }
}

fn item(label: impl Into<String>, command: Command, checked: bool) -> Item {
    let action = Action::ViewTool(command);
    if checked {
        Item::Checked(label.into(), action)
    } else {
        Item::Command(label.into(), action)
    }
}

impl Studio {
    pub(crate) fn camera_menu(&self) -> Vec<Item> {
        let s = &self.session;
        let info = &s.views.info;
        let mut entries = vec![];
        if info.can_restore {
            entries.push(item("返回之前的视角", Command::Back, false));
            entries.push(Item::Separator);
        }
        for (name, direction) in VIEWS {
            entries.push(item(
                name,
                Command::Direction(direction),
                view_title(s) == name,
            ));
        }
        entries.push(Item::Separator);
        entries.push(Item::Command(
            "切换透视 / 正交\tO".into(),
            Action::Projection,
        ));
        let cameras: Vec<_> = self
            .doc
            .nodes
            .iter()
            .enumerate()
            .filter(|(_, n)| {
                n.source == "camera" || n.components.iter().any(|c| c == "CameraComponent")
            })
            .map(|(i, n)| {
                let name = n
                    .name
                    .replace(['\t', '\r', '\n', '\0'], " ")
                    .replace('&', "&&");
                item(
                    format!("{}   ·   #{}", name, i + 1),
                    Command::Camera(i),
                    false,
                )
            })
            .collect();
        entries.push(if cameras.is_empty() {
            Item::Disabled("场景中没有摄像机".into())
        } else {
            Item::Group("从摄像机取景", cameras)
        });
        if s.ortho {
            entries.push(Item::Disabled("垂直视场角（仅透视）".into()));
        } else {
            let mut lenses = vec![
                Item::Disabled(format!("当前 {:.1}°", info.fov)),
                Item::Separator,
            ];
            for degrees in [15, 24, 30, 35, 45, 50, 60, 75, 90, 105, 120] {
                lenses.push(item(
                    format!("{degrees}°"),
                    Command::Fov(degrees),
                    (info.fov - f32::from(degrees)).abs() < 0.05,
                ));
            }
            entries.push(Item::Group("垂直视场角", lenses));
        }
        entries.push(Item::Separator);
        entries.push(Item::Command("聚焦所选\tF".into(), Action::Focus));
        entries.push(Item::Command("回到主摄像机\tHome".into(), Action::Home));
        entries
    }

    pub(crate) fn shading_menu(&self) -> Vec<Item> {
        use Mode::*;
        [
            (Lit, "光照\tAlt+1"),
            (Wire, "线框\tAlt+2"),
            (Unlit, "无光照\tAlt+3"),
            (WorldNormal, "世界法线"),
            (Roughness, "粗糙度"),
            (Metallic, "金属度"),
            (MaterialOcclusion, "材质环境遮蔽"),
            (Emissive, "自发光"),
            (ShadowCascades, "阴影级联"),
            (ProbeInfluence, "局部探针光照"),
            (LightOverlap, "局部灯光重叠"),
            (TransparentLayers, "透明网格叠层"),
            (ReflectionHits, "屏幕反射可信度"),
            (MotionVectors, "运动矢量"),
            (TemporalHistory, "时序历史权重"),
            (ReactiveMask, "时间抗锯齿响应"),
        ]
        .into_iter()
        .map(|(mode, label)| item(label, Command::Shading(mode), self.display.mode == mode))
        .collect()
    }

    pub(crate) fn show_menu(&self) -> Vec<Item> {
        use Command::Toggle;
        use Flag::*;
        let d = self.display;
        vec![
            item("纯净视图\tShift+G", Toggle(Clean), d.clean),
            Item::Separator,
            if self.grid {
                Item::Checked("网格\tG".into(), Action::Grid)
            } else {
                Item::Command("网格\tG".into(), Action::Grid)
            },
            item("摄像机与灯光图标", Toggle(Icons), !d.hide_icons),
            item("方向控件", Toggle(Orientation), !d.hide_orientation),
            item("变换手柄", Toggle(Handles), !d.hide_handles),
            Item::Separator,
            item("场景阴影", Toggle(Shadows), !d.hide_shadows),
            Item::Group(
                "场景帧率与画质",
                [
                    "跟随项目",
                    "画质优先",
                    "均衡",
                    "性能优先",
                    "性能优先 · 75% 渲染比例",
                    "高画质 · 目标 60 FPS",
                ]
                .into_iter()
                .enumerate()
                .map(|(i, label)| item(label, Command::Performance(i as u8), d.performance == i as u8))
                .collect(),
            ),
            item("场景 UI", Toggle(Ui), !d.hide_ui),
            Item::Separator,
            item("恢复默认显示", Command::ResetDisplay, false),
        ]
    }

    pub(crate) fn composition_menu(&self) -> Vec<Item> {
        let d = self.display;
        let aspects = [
            ("视口原比例", 0.),
            ("16:9", 16. / 9.),
            ("2.39:1", 2.39),
            ("4:3", 4. / 3.),
            ("1:1", 1.),
            ("9:16", 9. / 16.),
        ];
        let ratios = aspects
            .into_iter()
            .map(|(name, aspect)| item(name, Command::Aspect(aspect), d.aspect == aspect))
            .collect();
        let mut items = vec![];
        for (i, name) in ["无辅助线", "三分线", "中心十字线", "四等分线"]
            .into_iter()
            .enumerate()
        {
            items.push(item(name, Command::Grid(i as u8), d.guide == i as u8));
        }
        items.extend([
            Item::Separator,
            Item::Group("画幅参考框", ratios),
            item("安全框（90%）", Command::Toggle(Flag::Safe), d.safe),
            Item::Separator,
            item("清除全部构图辅助", Command::ClearGuides, false),
        ]);
        items
    }

    pub(crate) fn view_tool(&mut self, command: Command) {
        use Command::*;
        let nav = match command {
            Direction(action) => Some(json!({"action": action})),
            Camera(id) => Some(json!({"action": "camera", "id": id})),
            Fov(value) => Some(json!({"action": "fov", "value": value})),
            Back => Some(json!({"action": "backToView"})),
            _ => None,
        };
        if let Some(mut message) = nav {
            if self.session.can_edit_views() {
                self.session.handles.clear();
                self.session.ui_rect = None;
                message["op"] = "viewNavigation".into();
                self.viewport.post(message);
            }
        } else {
            if matches!(command, ResetDisplay) {
                self.set_grid(self.session.before_2d.is_some() || self.preferences.grid);
            }
            self.display.update(command);
            self.viewport
                .post(json!({"op":"viewportDisplay","display":self.display}));
        }
    }
}

impl Display {
    fn update(&mut self, command: Command) {
        match command {
            Command::Shading(mode) => self.mode = mode,
            Command::Performance(level) => self.performance = level,
            Command::Grid(i) => self.guide = i,
            Command::Aspect(a) => self.aspect = a,
            Command::Toggle(flag) => {
                let field = match flag {
                    Flag::Clean => &mut self.clean,
                    Flag::Icons => &mut self.hide_icons,
                    Flag::Orientation => &mut self.hide_orientation,
                    Flag::Handles => &mut self.hide_handles,
                    Flag::Shadows => &mut self.hide_shadows,
                    Flag::Ui => &mut self.hide_ui,
                    Flag::Safe => &mut self.safe,
                };
                *field = !*field;
            }
            Command::ClearGuides => (self.guide, self.aspect, self.safe) = (0, 0., false),
            Command::ResetDisplay => {
                *self = Self {
                    mode: self.mode,
                    guide: self.guide,
                    aspect: self.aspect,
                    safe: self.safe,
                    ..Self::default()
                }
            }
            _ => unreachable!("navigation handled separately"),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clean_view_and_resets_preserve_independent_choices() {
        let mut d = Display::default();
        d.update(Command::Shading(Mode::WorldNormal));
        d.update(Command::Grid(1));
        d.update(Command::Aspect(16. / 9.));
        d.update(Command::Toggle(Flag::Safe));
        d.update(Command::Toggle(Flag::Icons));
        d.update(Command::Toggle(Flag::Clean));
        d.update(Command::Toggle(Flag::Clean));
        assert!(d.hide_icons && d.safe && !d.clean);
        d.update(Command::ResetDisplay);
        assert!(!d.hide_icons && d.safe && d.guide == 1 && d.aspect > 1.);
        d.update(Command::ClearGuides);
        assert!(!d.safe && d.guide == 0 && d.aspect == 0.);
        assert_eq!(json!(d)["mode"], "WorldNormal");
    }

    #[test]
    fn view_hotkeys_leave_bookmarks_grid_and_quad_available() {
        assert!(shortcut("1", false, false).is_none());
        assert!(shortcut("g", false, false).is_none());
        assert!(shortcut("4", true, false).is_none());
        assert!(matches!(
            shortcut("3", true, false),
            Some(Command::Shading(Mode::Unlit))
        ));
        assert!(matches!(
            shortcut("g", false, true),
            Some(Command::Toggle(Flag::Clean))
        ));
    }
}
