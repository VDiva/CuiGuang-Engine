//! The scene always owns the native viewport. Docking changes the surrounding
//! GPUI panels and therefore never re-parents the swap chain.
use super::*;
use serde::{Deserialize, Serialize};
use std::{fs, io};

pub const PRESETS: [&str; 4] = ["关卡搭建", "UI 制作", "脚本调试", "动画与资源"];
pub const DEVICES: [(&str, [i32; 2]); 9] = [
    ("自由尺寸", [0, 0]), ("1280 × 720", [1280, 720]), ("1920 × 1080", [1920, 1080]),
    ("2560 × 1440", [2560, 1440]), ("1080 × 1920", [1080, 1920]),
    ("1080 × 2400", [1080, 2400]), ("2400 × 1080", [2400, 1080]),
    ("1024 × 768", [1024, 768]), ("768 × 1024", [768, 1024]),
];
pub const ZOOMS: [(&str, f32); 4] = [("适应", 1.), ("75%", 0.75), ("50%", 0.5), ("25%", 0.25)];

pub const SPEEDS: [(&str, f32); 7] = [
    ("0.125×", 0.125),
    ("0.25×", 0.25),
    ("0.5×", 0.5),
    ("1×", 1.),
    ("2×", 2.),
    ("4×", 4.),
    ("8×", 8.),
];

#[derive(Clone, Copy, PartialEq)]
pub enum Panel {
    Outliner,
    Details,
    Drawer,
}

#[derive(Clone, Copy)]
pub struct Drag {
    pub panel: Panel,
    pub origin: Point<Pixels>,
    pub target: Option<Target>,
}

#[derive(Clone, Copy)]
pub enum Target {
    Side { left: bool, top: bool },
    Bottom { full: bool },
}

impl Target {
    pub fn caption(self) -> &'static str {
        match self {
            Self::Side {
                left: true,
                top: true,
            } => "停靠到左上方",
            Self::Side {
                left: true,
                top: false,
            } => "停靠到左下方",
            Self::Side {
                left: false,
                top: true,
            } => "停靠到右上方",
            Self::Side {
                left: false,
                top: false,
            } => "停靠到右下方",
            Self::Bottom { full: true } => "停靠到窗口底部，横跨整个窗口",
            Self::Bottom { full: false } => "停靠到视口下方",
        }
    }
}

impl Drag {
    pub fn update(&mut self, pos: Point<Pixels>, size: gpui::Size<Pixels>) {
        let x = f32::from(pos.x);
        let y = f32::from(pos.y);
        let width = f32::from(size.width);
        let height = f32::from(size.height);
        let delta = pos - self.origin;
        let moved = f32::from(delta.x).hypot(f32::from(delta.y)) >= 6.;
        self.target = if !moved || x < 0. || x > width || y < 0. || y > height {
            None
        } else if self.panel == Panel::Drawer {
            Some(Target::Bottom {
                full: y >= height - 90.,
            })
        } else {
            Some(Target::Side {
                left: x < width * 0.5,
                top: y < height * 0.5,
            })
        };
    }
}

#[derive(Clone, Copy, Serialize, Deserialize)]
#[serde(default)]
pub struct Layout {
    pub preset: usize,
    pub device: usize,
    pub zoom: usize,
    pub safe_area: bool,
    pub logs: bool,
    pub tree_left: bool,
    pub details_left: bool,
    pub details_first: bool,
    pub full_drawer: bool,
    pub tree_width: f32,
    pub speed_index: usize,
    pub toolbar_docked: bool,
}

impl Default for Layout {
    fn default() -> Self {
        Self {
            preset: 0, device: 0, zoom: 0, safe_area: false, logs: false,
            tree_left: false,
            details_left: false,
            details_first: false,
            full_drawer: false,
            tree_width: 252.,
            speed_index: 3,
            toolbar_docked: false,
        }
    }
}

impl Layout {
    pub fn level() -> Self {
        Self { tree_left: true, tree_width: 222., ..Self::default() }
    }

    fn validate(&mut self) {
        if self.preset >= PRESETS.len() { self.preset = 0; }
        if self.device >= DEVICES.len() { self.device = 0; }
        if self.zoom >= ZOOMS.len() { self.zoom = 0; }
        if self.speed_index >= SPEEDS.len() { self.speed_index = 3; }
    }

    // Scale the HWND, never the target framebuffer. Input uses these same bounds.
    pub fn game_bounds(self, area: Bounds<Pixels>) -> Bounds<Pixels> {
        let [w, h] = DEVICES[self.device].1;
        if w == 0 { return area; }
        let ratio = (f32::from(area.size.width) / w as f32)
            .min(f32::from(area.size.height) / h as f32) * ZOOMS[self.zoom].1;
        Bounds::centered_at(area.center(), size(px(w as f32 * ratio), px(h as f32 * ratio)))
    }

    pub fn split(self) -> bool {
        self.tree_left != self.details_left
    }

    pub fn speed(self) -> f32 {
        SPEEDS[self.speed_index].1
    }

    pub fn place(&mut self, panel: Panel, target: Target) {
        match (panel, target) {
            (Panel::Outliner, Target::Side { left, top }) => {
                self.tree_left = left;
                self.details_first = !top;
            }
            (Panel::Details, Target::Side { left, top }) => {
                self.details_left = left;
                self.details_first = top;
            }
            (Panel::Drawer, Target::Bottom { full }) => self.full_drawer = full,
            _ => {}
        }
    }
}

#[derive(Serialize, Deserialize)]
struct SavedLayout {
    layout: Layout,
    outliner: f32,
    right: f32,
    bottom: f32,
    drawer_closed: bool,
}

pub(crate) fn location() -> Option<PathBuf> {
    std::env::var_os("CUIGUANG_HUB_HOME")
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .or_else(|| {
            std::env::var_os("LOCALAPPDATA").map(|root| PathBuf::from(root).join("CuiGuang"))
        })
        .map(|home| home.join("Studio/level-layout.json"))
}

impl Session {
    pub fn side_width(&self) -> f32 {
        self.right
            + 4.
            + if self.layout.split() {
                self.layout.tree_width + 4.
            } else {
                0.
            }
    }

    fn restore(&mut self, saved: SavedLayout) {
        self.layout = saved.layout;
        self.layout.validate();
        self.console = self.layout.logs;
        self.outliner = saved.outliner;
        self.right = saved.right;
        self.bottom = saved.bottom;
        self.drawer_closed = saved.drawer_closed;
    }

    pub fn restore_layout(&mut self) {
        if let Some(file) = location()
            && let Ok(bytes) = fs::read(file)
            && let Ok(saved) = serde_json::from_slice(&bytes)
        {
            self.restore(saved);
        }
    }

    pub fn save_layout(&self) -> io::Result<()> {
        self.write_layout(None)
    }

    pub fn save_workspace(&mut self, index: usize) -> io::Result<()> {
        self.write_layout(Some(index))?;
        self.layout.preset = index;
        Ok(())
    }

    pub fn load_workspace(&mut self, index: usize) {
        if let Some(path) = location()
            && let Ok(bytes) = fs::read(path.with_file_name(format!("workspace-{index}.json")))
            && let Ok(saved) = serde_json::from_slice(&bytes)
        {
            self.restore(saved);
            self.layout.preset = index;
            return;
        }
        let mut layout = Layout { preset: index, ..Layout::level() };
        (self.outliner, self.right, self.bottom) = Self::DEFAULT_LAYOUT;
        match index {
            1 => {
                layout.device = 2;
                layout.safe_area = true;
                layout.toolbar_docked = true;
                self.right = 400.;
                self.bottom = 210.;
            }
            2 => {
                layout.tree_left = false;
                layout.full_drawer = true;
                layout.logs = true;
                self.outliner = 206.;
                self.bottom = 326.;
            }
            3 => {
                layout.full_drawer = true;
                self.bottom = 350.;
                layout.tree_width = 250.;
            }
            _ => {}
        }
        self.layout = layout;
        self.console = layout.logs;
        self.drawer_closed = false;
    }

    fn write_layout(&self, slot: Option<usize>) -> io::Result<()> {
        let path = location().ok_or_else(|| io::Error::other("找不到用户设置目录"))?;
        let path = slot.map_or(path.clone(), |i| path.with_file_name(format!("workspace-{i}.json")));
        fs::create_dir_all(path.parent().unwrap())?;
        let scratch = path.with_extension(format!("{}.tmp", std::process::id()));
        let saved = SavedLayout {
            layout: Layout { logs: self.console && !self.profiling,
                preset: slot.unwrap_or(self.layout.preset), ..self.layout },
            outliner: self.outliner,
            right: self.right,
            bottom: self.bottom,
            drawer_closed: self.drawer_closed,
        };
        fs::write(&scratch, serde_json::to_vec_pretty(&saved)?)?;
        fs::rename(scratch, path)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use gpui::point;

    #[test]
    fn docking_cancels_small_drags_and_separates_then_restacks_panels() {
        let mut d = Drag {
            panel: Panel::Outliner,
            origin: point(px(1100.), px(90.)),
            target: None,
        };
        let bounds = size(px(1400.), px(780.));
        d.update(point(px(1103.), px(92.)), bounds);
        assert!(d.target.is_none());
        let mut l = Layout::default();
        d.update(point(px(80.), px(80.)), bounds);
        l.place(d.panel, d.target.unwrap());
        assert!(l.split() && l.tree_left);
        d.update(point(px(1300.), px(540.)), bounds);
        l.place(d.panel, d.target.unwrap());
        assert!(!l.split() && l.details_first && !l.tree_left);
        d.update(point(px(-1.), px(70.)), bounds);
        assert!(d.target.is_none());
    }

    #[test]
    fn preview_respects_orientation_zoom_and_old_layouts() {
        let area = Bounds::new(point(px(200.), px(100.)), size(px(960.), px(540.)));
        let mut l: Layout = serde_json::from_str(r#"{"tree_left":false}"#).unwrap();
        assert_eq!(l.game_bounds(area), area);
        l.device = 4;
        let phone = l.game_bounds(area);
        assert_eq!(phone.center(), area.center());
        assert_eq!(phone.size.height, px(540.));
        assert!(phone.size.width < px(304.));
        l.zoom = 2;
        assert_eq!(l.game_bounds(area).size.height, px(270.));
        l.device = usize::MAX;
        l.preset = 55;
        l.validate();
        assert_eq!((l.device, l.preset), (0, 0));
    }

    #[test]
    fn stored_dimensions_fit_a_smaller_window() {
        let mut s = Session::default();
        let saved = SavedLayout {
            layout: Layout {
                tree_left: true,
                tree_width: 600.,
                speed_index: 999,
                ..Layout::default()
            },
            right: 650.,
            bottom: 380.,
            outliner: 340.,
            drawer_closed: false,
        };
        let bytes = serde_json::to_vec(&saved).unwrap();
        s.restore(serde_json::from_slice(&bytes).unwrap());
        s.fit_panels(1100., 680.);
        assert!(s.side_width() <= 528.);
        assert_eq!(s.layout.speed(), 1.);
        assert!(s.layout.split());
    }
}
