use super::*;
use gpui::{NavigationDirection, ScrollDelta, ScrollEvent};
use windows_sys::Win32::{Foundation::POINT, UI::Input::KeyboardAndMouse::*};

pub fn mouse_name(button: MouseButton) -> &'static str {
    match button {
        MouseButton::Left => "Mouse0",
        MouseButton::Right => "Mouse1",
        MouseButton::Middle => "Mouse2",
        MouseButton::Navigate(NavigationDirection::Back) => "Mouse3",
        MouseButton::Navigate(NavigationDirection::Forward) => "Mouse4",
    }
}

// GPUI sends lines after applying the Windows wheel settings. Scripts expect
// notches, including fractional notches on high resolution mice.
fn wheel_scale(action: u32) -> f32 {
    let mut amount = 3u32;
    // SAFETY: both SPI queries write one UINT to the supplied local variable.
    unsafe { SystemParametersInfoW(action, 0, (&mut amount as *mut u32).cast(), 0) };
    amount.max(1) as f32
}

fn wheel_delta(lines: Point<f32>, shift: bool, chars: f32, rows: f32) -> (f32, f32) {
    let x = lines.x / chars;
    let y = lines.y / rows;
    if shift { (0., y + x) } else { (-x, y) }
}

// Balance each ShowCursor call, even on bridge disconnect or closing a
// window while playing. Never confine the desktop cursor to a clipping rect.
#[derive(Default)]
pub struct PlayCursor {
    requested: bool,
    center: Option<(i32, i32)>,
}

impl PlayCursor {
    pub fn request(&mut self, locked: bool) {
        self.requested = locked;
        if !locked {
            self.release();
        }
    }

    pub fn capture(&mut self, view: &Viewport) {
        if self.requested && self.center.is_none()
            && let Some((x, y)) = view.screen_center()
        {
            // SAFETY: view validated the foreground HWND on this UI thread.
            unsafe {
                if SetCursorPos(x, y) != 0 {
                    ShowCursor(0);
                    self.center = Some((x, y));
                }
            }
        }
    }

    pub fn release(&mut self) {
        if self.center.take().is_some() {
            // SAFETY: matched with the capture above on the same window thread.
            unsafe { ShowCursor(1) };
        }
    }

    pub fn motion(&mut self, view: &Viewport) -> bool {
        let Some((x, y)) = self.center else { return false };
        let Some(next) = view.screen_center() else {
            self.release();
            return false;
        };
        let mut position = POINT::default();
        // SAFETY: read current physical position rather than queued WM_MOUSEMOVE
        // coordinates. The warp itself also generates a movement event.
        if unsafe { GetCursorPos(&mut position) } == 0 {
            self.release();
            return false;
        }
        let (dx, dy) = (position.x - x, position.y - y);
        if (dx, dy) != (0, 0) || next != (x, y) {
            if unsafe { SetCursorPos(next.0, next.1) } == 0 {
                self.release();
                return false;
            }
            self.center = Some(next);
            view.post(json!({"op":"relative","x":dx,"y":dy}));
        }
        true
    }
}

impl Drop for PlayCursor {
    fn drop(&mut self) {
        self.release();
    }
}

impl Studio {
    pub fn accepts_game_input(&self) -> bool {
        self.session.playing && self.session.game && !self.session.paused
            && !self.session.game_released && self.session.text.is_none() && self.entry.is_none()
            && self.session.slider.is_none() && self.scrub.is_none()
    }

    pub fn release_game_input(&mut self) {
        if self.session.playing && self.session.game && !self.session.game_released {
            self.session.game_released = true;
            self.release_keys();
        }
    }

    pub fn game_button(&mut self, key: &str, down: bool) {
        let changed = if down {
            self.session.held.insert(key.into())
        } else {
            self.session.held.remove(key)
        };
        if changed {
            self.viewport.post(json!({"op":"key","key":key,"down":down}));
        }
    }

    pub fn game_modifiers(&mut self) {
        if !self.accepts_game_input() {
            return;
        }
        for (code, key) in [
            (VK_LSHIFT, "LeftShift"), (VK_RSHIFT, "RightShift"),
            (VK_LCONTROL, "LeftCtrl"), (VK_RCONTROL, "RightCtrl"),
            (VK_LMENU, "LeftAlt"), (VK_RMENU, "RightAlt"),
        ] {
            // SAFETY: query this window thread's key state for the current event.
            self.game_button(key, unsafe { GetKeyState(code.into()) } < 0);
        }
    }

    pub fn game_scroll(&self, event: &ScrollEvent) {
        if !self.accepts_game_input() {
            return;
        }
        let (x, y) = match event.delta {
            ScrollDelta::Lines(delta) => wheel_delta(delta, event.modifiers.shift,
                wheel_scale(SPI_GETWHEELSCROLLCHARS), wheel_scale(SPI_GETWHEELSCROLLLINES)),
            ScrollDelta::Pixels(delta) => (-f32::from(delta.x)/48., f32::from(delta.y)/48.),
        };
        // The first wheel event after changing views can precede any mouse move.
        let bounds = self.viewport.bounds.get();
        if bounds.contains(&event.position) && bounds.size.width > px(0.) && bounds.size.height > px(0.) {
            let p = event.position - bounds.origin;
            self.viewport.post(json!({"op":"scroll","x":x,"y":y,
                "pointerX":p.x / bounds.size.width, "pointerY":p.y / bounds.size.height}));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn game_mouse_buttons_match_native_window() {
        assert_eq!(MouseButton::all().into_iter().map(mouse_name).collect::<Vec<_>>(),
            ["Mouse0", "Mouse1", "Mouse2", "Mouse3", "Mouse4"]);
    }

    #[test]
    fn game_wheel_reverses_gpui_line_scaling_and_shift_remapping() {
        assert_eq!(wheel_delta(gpui::point(0., -1.5), false, 2., 3.), (0., -0.5));
        assert_eq!(wheel_delta(gpui::point(2., 0.), true, 2., 3.), (0., 1.));
        assert_eq!(wheel_delta(gpui::point(2., 0.), false, 2., 3.), (-1., 0.));
    }
}
