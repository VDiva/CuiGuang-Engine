//! Main viewport world authoring. The bridge owns the sketch, world-space
//! raycasts and undo transactions. Rust keeps only the palette and pointer state.
#[cfg(test)]
mod tests;
use super::*;
use gpui::Modifiers;
use serde::Deserialize;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Mode {
    Terrain,
    Foliage,
    Spline,
    Blocks,
}

pub(crate) const MODES: [Mode; 4] = [Mode::Terrain, Mode::Foliage, Mode::Spline, Mode::Blocks];

impl Mode {
    pub fn key(self) -> &'static str {
        ["terrain", "foliage", "spline", "blocks"][self as usize]
    }

    pub fn title(self) -> &'static str {
        ["地形雕刻", "植被绘制", "样条路径", "白盒建模"][self as usize]
    }

    pub fn caption(self) -> &'static str {
        ["地形", "植被", "样条", "白盒"][self as usize]
    }

    pub fn icon(self) -> &'static str {
        ["terrain", "foliage", "spline", "wire"][self as usize]
    }

    pub fn tools(self) -> &'static [(&'static str, &'static str, &'static str)] {
        match self {
            Self::Terrain => &[
                ("raise", "抬高", "raise"),
                ("lower", "降低", "lower"),
                ("smooth", "平滑", "smooth"),
                ("level", "平整", "level"),
                ("turf", "草地", "foliage"),
                ("sand", "沙地", "dots"),
                ("stone", "岩石", "terrain"),
                ("snow", "积雪", "snow"),
            ],
            Self::Foliage => &[
                ("fir", "针叶树", "fir"),
                ("grass", "草丛", "foliage"),
                ("erase", "擦除", "eraser"),
            ],
            Self::Spline => &[
                ("road", "道路", "road"),
                ("river", "河流", "water"),
                ("fence", "围栏", "fence"),
                ("patrol", "巡逻", "spline"),
            ],
            Self::Blocks => &[
                ("wall", "墙体", "wall"),
                ("stairs", "楼梯", "stairs"),
                ("room", "房间", "wire"),
                ("cabin", "小屋", "home"),
                ("erase", "擦除", "eraser"),
            ],
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) enum Param {
    Radius,
    Strength,
    Level,
    Density,
    Scale,
    Width,
    Speed,
    Height,
    Depth,
    Yaw,
    Steps,
}
use Param::*;

impl Param {
    pub fn label(self) -> &'static str {
        [
            "半径",
            "强度",
            "目标高度",
            "密度",
            "缩放",
            "宽度",
            "速度",
            "高度",
            "深度",
            "旋转",
            "阶数",
        ][self as usize]
    }
    // min, max, quantum, initial
    fn limits(self, profile: &str) -> (f32, f32, f32, f32) {
        match self {
            Radius => (0.5, 9., 0.1, 2.5),
            Strength => (0.05, 1., 0.05, 0.4),
            Level => (-32., 32., 0.1, 0.),
            Density => (1., 32., 1., 8.),
            Scale => (0.3, 2.5, 0.05, 1.),
            Width if profile == "fence" => (0.2, 14., 0.1, 1.2),
            Width if matches!(profile, "room" | "cabin") => (0.2, 14., 0.1, 4.),
            Width => (0.2, 14., 0.1, 3.),
            Speed if profile == "patrol" => (0.5, 50., 0.5, 2.),
            Speed => (-50., 50., 0.5, 2.),
            Height => (0.2, 9., 0.1, 2.5),
            Depth if matches!(profile, "stairs" | "room" | "cabin") => (0.1, 14., 0.1, 3.),
            Depth => (0.1, 14., 0.1, 0.4),
            Yaw => (-180., 180., 1., 0.),
            Steps => (2., 24., 1., 6.),
        }
    }
    fn quantize(self, profile: &str, value: f32) -> f32 {
        let (min, max, step, initial) = self.limits(profile);
        if !value.is_finite() {
            return initial;
        }
        ((value / step).round() * step).clamp(min, max)
    }
}

#[derive(Default, Deserialize)]
#[serde(default)]
pub(crate) struct Root {
    pub id: usize,
    pub name: String,
}

#[derive(Default, Deserialize)]
#[serde(default)]
pub(crate) struct LineItem {
    pub id: usize,
    pub tool: String,
    pub width: f32,
    pub speed: f32,
}

impl LineItem {
    fn index(&self) -> Option<usize> {
        Mode::Spline.tools().iter().position(|t| t.0 == self.tool)
    }
    pub fn title(&self) -> String {
        let kind = self.index().map_or("路径", |i| Mode::Spline.tools()[i].1);
        format!("第 {} 条 · {}", self.id + 1, kind)
    }
}

#[derive(Default, Deserialize)]
#[serde(default)]
pub(crate) struct Snapshot {
    pub mode: String,
    pub id: Option<i64>,
    pub name: String,
    pub roots: Vec<Root>,
    pub points: usize,
    pub plants: usize,
    pub lines: usize,
    #[serde(rename = "lineItems")]
    pub line_items: Vec<LineItem>,
    #[serde(rename = "editingLine")]
    editing_line: Option<i64>,
    pub blocks: usize,
    pub message: String,
}

impl Snapshot {
    pub fn editing(&self) -> Option<usize> {
        self.editing_line.and_then(|id| usize::try_from(id).ok())
    }
}

pub(crate) struct World {
    pub mode: Option<Mode>,
    pub snapshot: Snapshot,
    selected: [usize; 4],
    values: std::collections::HashMap<(&'static str, Param), f32>,
    track: Option<(Param, f32, f32)>,
    stroke: Option<[f32; 2]>,
    hover: bool,
    pending_hover: Option<([f32; 2], Modifiers)>,
    activating: bool,
}

#[derive(Clone, Copy)]
enum Pointer {
    Press([f32; 2]),
    Move([f32; 2]),
    Release(Option<[f32; 2]>),
    Cancel,
}

impl Default for World {
    fn default() -> Self {
        Self {
            mode: None,
            snapshot: Snapshot::default(),
            selected: [0; 4],
            values: Default::default(),
            track: None,
            stroke: None,
            hover: false,
            pending_hover: None,
            activating: false,
        }
    }
}

impl World {
    // Only a press inside the view starts a transaction. A release outside
    // finishes a paint stroke at its last valid hit; a placement is cancelled.
    fn pointer(&mut self, event: Pointer) -> Option<(&'static str, Option<[f32; 2]>)> {
        let mode = self.mode?;
        if self.tracking() {
            return None;
        }
        match event {
            Pointer::Press(p) if !self.drawing() => {
                self.pending_hover = None;
                self.stroke = Some(p);
                self.hover = true;
                Some(("begin", Some(p)))
            }
            Pointer::Move(p) if self.stroke.is_some_and(|last| last != p) => {
                self.stroke = Some(p);
                Some(("drag", Some(p)))
            }
            Pointer::Release(point) => {
                let last = self.stroke.take()?;
                if point.is_none() && matches!(mode, Mode::Spline | Mode::Blocks) {
                    Some(("cancel", None))
                } else {
                    Some(("end", Some(point.unwrap_or(last))))
                }
            }
            Pointer::Cancel => self.stroke.take().map(|_| ("cancel", None)),
            _ => None,
        }
    }

    pub fn brush(&self, mode: Mode) -> (&'static str, &'static str, &'static str) {
        mode.tools()[self.selected[mode as usize]]
    }
    pub fn parameters(&self, mode: Mode) -> &'static [Param] {
        match (mode, self.brush(mode).0) {
            (Mode::Terrain, "level") => &[Radius, Strength, Level],
            (Mode::Terrain, _) => &[Radius, Strength],
            (Mode::Foliage, "erase") => &[Radius],
            (Mode::Foliage, _) => &[Radius, Density, Scale],
            (Mode::Spline, "patrol") => &[Speed],
            (Mode::Spline, "river") => &[Width, Speed],
            (Mode::Spline, _) => &[Width],
            (Mode::Blocks, "erase") => &[],
            (Mode::Blocks, "stairs") => &[Width, Height, Depth, Yaw, Steps],
            (Mode::Blocks, _) => &[Width, Height, Depth, Yaw],
        }
    }

    pub fn choose(&mut self, mode: Mode, index: usize) {
        if self.mode != Some(mode) || index >= mode.tools().len() || self.drawing() {
            return;
        }
        self.selected[mode as usize] = index;
    }
    pub fn drawing(&self) -> bool {
        self.stroke.is_some()
    }
    pub fn tracking(&self) -> bool {
        self.track.is_some()
    }
    pub fn draft(&self) -> bool {
        self.mode == Some(Mode::Spline)
            && (self.snapshot.points > 0 || self.snapshot.editing().is_some())
    }

    fn update_snapshot(&mut self, state: Snapshot) {
        // The bridge reports every knot change. Import the line parameters
        // only when entering an edit so later reports keep the user's changes.
        if self.mode == Some(Mode::Spline)
            && let Some(id) = state.editing()
            && (self.snapshot.editing() != Some(id) || self.snapshot.id != state.id)
            && let Some(line) = state.line_items.iter().find(|l| l.id == id)
            && let Some(index) = line.index()
        {
            self.selected[Mode::Spline as usize] = index;
            let profile = self.profile();
            for (p, value) in [(Width, line.width), (Speed, line.speed)] {
                let (min, max, ..) = p.limits(profile);
                self.values.insert((profile, p), value.clamp(min, max));
            }
        }
        self.snapshot = state;
    }
    fn profile(&self) -> &'static str {
        match self.mode {
            Some(mode @ (Mode::Spline | Mode::Blocks)) => self.brush(mode).0,
            Some(mode) => mode.key(),
            None => "",
        }
    }
    pub fn value(&self, p: Param) -> f32 {
        let profile = self.profile();
        self.values
            .get(&(profile, p))
            .copied()
            .unwrap_or_else(|| p.limits(profile).3)
    }
    pub fn label(&self, p: Param) -> String {
        let v = self.value(p);
        match p {
            Density | Steps => format!("{v:.0}"),
            Yaw => format!("{v:.0}°"),
            Strength => format!("{:.0}%", v * 100.),
            Scale => format!("{v:.2}×"),
            _ => format!("{v:.1}"),
        }
    }
    pub fn fraction(&self, p: Param) -> f32 {
        let (min, max, ..) = p.limits(self.profile());
        (self.value(p) - min) / (max - min)
    }
    pub fn nudge(&mut self, p: Param, steps: f32) {
        let profile = self.profile();
        let next = p.quantize(profile, self.value(p) + steps * p.limits(profile).2);
        self.values.insert((profile, p), next);
    }
    pub fn reset(&mut self, p: Param) {
        self.values.remove(&(self.profile(), p));
    }
    pub fn start_track(&mut self, p: Param, rect: Bounds<Pixels>, x: Pixels) {
        if self.drawing() || rect.size.width <= px(0.) {
            return;
        }
        self.track = Some((p, rect.origin.x.into(), rect.size.width.into()));
        self.move_track(x);
    }
    fn move_track(&mut self, x: Pixels) {
        if let Some((p, start, width)) = self.track {
            let profile = self.profile();
            let (min, max, ..) = p.limits(profile);
            let unit = ((f32::from(x) - start) / width).clamp(0., 1.);
            self.values
                .insert((profile, p), p.quantize(profile, min + unit * (max - min)));
        }
    }
    fn packet(
        &self,
        phase: &str,
        position: Option<[f32; 2]>,
        mods: Modifiers,
        snap: f32,
        id: Option<usize>,
    ) -> Option<Value> {
        let mode = self.mode?;
        let mut message = json!({
            "op":"worldTool","phase":phase,"mode":mode.key(),"tool":self.brush(mode).0,
            "radius":self.value(Radius),"strength":self.value(Strength),"level":self.value(Level),
            "density":self.value(Density) as u32,"scale":self.value(Scale),
            "width":self.value(Width),"height":self.value(Height),"depth":self.value(Depth),
            "yaw":self.value(Yaw),"steps":self.value(Steps) as u32,"speed":self.value(Speed),
            "shift":mods.shift,"ctrl":mods.control,"snap":snap,
        });
        if let Some([x, y]) = position {
            message["x"] = json!(x);
            message["y"] = json!(y);
        }
        if let Some(id) = id {
            message["id"] = json!(id);
        }
        Some(message)
    }
}

impl Studio {
    fn post_world(
        &self,
        phase: &str,
        position: Option<[f32; 2]>,
        mods: Modifiers,
        id: Option<usize>,
    ) {
        let snap = self.snap_steps(mods.control)[0];
        if let Some(data) = self.session.world.packet(phase, position, mods, snap, id) {
            self.viewport.post(data);
        }
    }

    pub(crate) fn world_phase(&self, phase: &str, id: Option<usize>) {
        self.post_world(phase, None, Modifiers::default(), id);
    }

    fn world_pointer(&mut self, event: Pointer, mods: Modifiers) {
        if let Some((phase, position)) = self.session.world.pointer(event) {
            self.post_world(phase, position, mods, None);
        }
    }

    pub(crate) fn world_leave(&mut self) {
        self.session.world.pending_hover = None;
        if std::mem::take(&mut self.session.world.hover) {
            self.world_phase("leave", None);
        }
    }
    pub(crate) fn cancel_world_pointer(&mut self) {
        self.session.world.track = None;
        self.world_pointer(Pointer::Cancel, Modifiers::default());
        self.world_leave();
    }

    pub(crate) fn exit_world(&mut self) {
        if self.session.world.mode.is_none() {
            return;
        }
        self.cancel_world_pointer();
        self.world_phase("exit", None);
        self.session.world.mode = None;
        self.session.world.activating = false;
        self.session.world.snapshot = Snapshot::default();
        self.set_tool();
        self.status = "已返回选择模式".into();
    }

    pub(crate) fn confirm_world_change(&self, window: &Window) -> bool {
        !self.session.world.draft()
            || commands::confirm(
                window,
                "放弃未完成的样条路径并继续？\n若要保留控制点，请取消并按 Enter 完成路径。",
            )
    }

    pub(crate) fn hold_world_draft(&mut self) -> bool {
        if !self.session.world.draft() {
            return false;
        }
        self.status = "当前样条还未提交。按 Enter 完成路径，或按 Esc 取消。".into();
        true
    }

    pub(crate) fn activate_world(&mut self, mode: Mode) {
        self.cancel_world_pointer();
        self.abort_gesture();
        self.cancel_placement();
        self.stop_flight();
        self.drag = None;
        self.session.orbit = false;
        self.session.place_kind = None;
        self.session.placement_palette = false;
        self.session.assets.tree.focus = false;
        self.session.selected_asset = None;
        self.session.anchor_picker = false;
        self.session.slider = None;
        self.session.handles.clear();
        self.session.ui_rect = None;
        self.wide = false;
        if self.session.game {
            self.request(json!({"op":"view","game":false}));
        }
        if let Some((ortho, grid)) = self.session.before_2d.take() {
            self.session.ortho = ortho;
            self.set_grid(grid);
            self.viewport.post(json!({"op":"planeView","value":false}));
        }
        let previous = self.session.world.mode;
        let root = self
            .session
            .world
            .snapshot
            .id
            .and_then(|i| usize::try_from(i).ok());
        self.session.world.mode = Some(mode);
        self.session.world.activating = true;
        if previous != Some(mode) {
            self.session.world.snapshot.points = 0;
            self.session.world.snapshot.editing_line = None;
        }
        self.world_phase("activate", root);
        self.status = format!(
            "{}   ·   左键编辑   ·   右键导航   ·   Esc 返回选择",
            mode.title()
        );
    }

    pub(crate) fn world_state(&mut self, message: Value) {
        let Ok(state) = serde_json::from_value::<Snapshot>(message) else {
            return;
        };
        if state.mode == "select" {
            if self.session.world.activating && state.message.is_empty() {
                return;
            }
            if !state.message.is_empty() {
                self.error(&state.message);
            }
            self.session.world.mode = None;
            self.session.world.stroke = None;
            self.session.world.track = None;
            self.session.world.hover = false;
            self.session.world.pending_hover = None;
            self.session.world.snapshot = Snapshot::default();
            return;
        }
        if !self
            .session
            .world
            .mode
            .is_some_and(|mode| mode.key() == state.mode)
        {
            return;
        }
        if !state.message.is_empty() {
            self.status = state.message.clone();
            self.failed = false;
        }
        self.session.world.activating = false;
        self.session.world.update_snapshot(state);
    }

    pub(crate) fn world_press(&mut self, e: &gpui::MouseDownEvent) -> bool {
        if self.session.world.mode.is_none() {
            return false;
        }
        if self.session.world.drawing() || self.session.world.tracking() || self.drag.is_some() {
            return true;
        }
        if e.button != MouseButton::Left || e.modifiers.alt {
            self.world_leave();
            return false;
        }
        if let Some(position) = asset_menu::viewport_point(self.viewport.bounds.get(), e.position) {
            self.world_pointer(Pointer::Press(position), e.modifiers);
        }
        true
    }

    pub(crate) fn world_release(&mut self, e: &gpui::MouseUpEvent) -> bool {
        if e.button != MouseButton::Left {
            return false;
        }
        if self.session.world.tracking() {
            self.session.world.move_track(e.position.x);
            self.session.world.track = None;
            return true;
        }
        if self.session.world.drawing() {
            let point = asset_menu::viewport_point(self.viewport.bounds.get(), e.position);
            self.world_pointer(Pointer::Release(point), e.modifiers);
            if point.is_none() {
                self.world_leave();
            }
            return true;
        }
        false
    }

    pub(crate) fn world_motion(&mut self, e: &MouseMoveEvent, cx: &mut Context<Self>) -> bool {
        if self.session.world.mode.is_none() {
            return false;
        }
        if self.session.world.tracking() {
            if e.pressed_button == Some(MouseButton::Left) {
                self.session.world.move_track(e.position.x);
            } else {
                self.session.world.track = None;
            }
            cx.notify();
            return true;
        }
        if self.drag.is_some()
            || self.session.game
            || self.session.playing
            || self.loading
            || self.saving
            || self.session.busy
            || !self.has_frame
            || cx.has_active_drag()
        {
            self.cancel_world_pointer();
            return false;
        }
        let position = asset_menu::viewport_point(self.viewport.bounds.get(), e.position);
        if self.session.world.drawing() {
            if e.pressed_button != Some(MouseButton::Left) {
                self.cancel_world_pointer();
            } else if let Some(point) = position {
                self.world_pointer(Pointer::Move(point), e.modifiers);
            } else {
                // Finish at the last hit. Re-entering with the button held
                // must not bridge a long mark across the view.
                self.world_pointer(Pointer::Release(None), e.modifiers);
                self.world_leave();
            }
            return true;
        }
        if e.pressed_button.is_some() || position.is_none() || e.modifiers.alt {
            self.world_leave();
            return false;
        }
        self.session.world.hover = true;
        self.schedule_world_hover(position.unwrap(), e.modifiers, cx);
        true
    }

    fn schedule_world_hover(&mut self, point: [f32; 2], mods: Modifiers, cx: &mut Context<Self>) {
        // Collapse high-frequency mouse movement to the last cursor position.
        // Never delay begin/drag/end samples or let a queued hover follow a press.
        if self
            .session
            .world
            .pending_hover
            .replace((point, mods))
            .is_some()
        {
            return;
        }
        cx.spawn(async move |this, cx| {
            cx.background_executor()
                .timer(Duration::from_millis(12))
                .await;
            let _ = this.update(cx, |studio, _| {
                if let Some((point, mods)) = studio.session.world.pending_hover.take() {
                    studio.post_world("hover", Some(point), mods, None);
                }
            });
        })
        .detach();
    }

    pub(crate) fn refresh_world_hover(
        &mut self,
        w: &Window,
        mods: Modifiers,
        cx: &mut Context<Self>,
    ) {
        if self.session.world.hover
            && !self.session.world.drawing()
            && let Some(point) =
                asset_menu::viewport_point(self.viewport.bounds.get(), w.mouse_position())
        {
            if mods.alt {
                self.world_leave();
            } else {
                self.schedule_world_hover(point, mods, cx);
            }
        }
    }

    pub(crate) fn world_key(
        &mut self,
        event: &KeyDownEvent,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) -> bool {
        let k = event.keystroke.key.as_str();
        let m = event.keystroke.modifiers;
        if m.shift
            && !m.control
            && !m.alt
            && !event.is_held
            && !self.session.playing
            && matches!(k, "1" | "2" | "3" | "4" | "5")
        {
            let action = match k {
                "1" => Action::Tool(commands::Tool::Move),
                "2" => Action::World(Mode::Terrain),
                "3" => Action::World(Mode::Foliage),
                "4" => Action::World(Mode::Spline),
                "5" => Action::World(Mode::Blocks),
                _ => unreachable!(),
            };
            self.act(action, w, cx);
            return true;
        }
        let Some(mode) = self.session.world.mode else {
            return false;
        };
        if k == "escape" {
            if self.session.world.drawing() || self.session.world.tracking() {
                self.cancel_world_pointer();
            } else if self.session.world.draft() {
                self.world_phase("cancel", None);
            } else {
                self.act(Action::Tool(commands::Tool::Move), w, cx);
            }
        } else if self.session.world.drawing() || self.session.world.tracking() {
            return true;
        } else if mode == Mode::Spline
            && (k == "backspace"
                || (m.control && k == "z" && !m.shift && self.session.world.draft()))
        {
            self.world_phase("back", None);
        } else if mode == Mode::Spline && k == "enter" {
            if !event.is_held {
                self.world_phase("finish", None);
            }
        } else if matches!(k, "[" | "]") && !m.control {
            if let Some(&param) = self.session.world.parameters(mode).first() {
                self.session
                    .world
                    .nudge(param, if k == "[" { -1. } else { 1. });
                self.refresh_world_hover(w, m, cx);
            }
        } else if matches!(k, "delete" | "f2") {
            self.status = "按 Esc 返回选择模式，再编辑场景对象。".into();
        } else {
            return false;
        }
        cx.notify();
        true
    }
}
