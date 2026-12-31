//! The scene always owns the native viewport. Docking changes the surrounding
//! GPUI panels and therefore never re-parents the swap chain.
use super::*;
use serde::{Deserialize, Serialize};
use std::{fs, io};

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

fn location() -> Option<PathBuf> {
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
        if self.layout.speed_index >= SPEEDS.len() {
            self.layout.speed_index = 3;
        }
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
        let path = location().ok_or_else(|| io::Error::other("找不到用户设置目录"))?;
        fs::create_dir_all(path.parent().unwrap())?;
        let scratch = path.with_extension(format!("{}.tmp", std::process::id()));
        let saved = SavedLayout {
            layout: self.layout,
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
