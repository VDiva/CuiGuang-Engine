//! Camera navigation belongs to the scene view, separate from gameplay keys.
//! Only changes cross the pipe. The renderer integrates the resulting state.
use super::Studio;
use gpui::MouseButton;
use serde_json::json;

#[derive(Default)]
pub(crate) struct Flight(u8);

impl Flight {
    // Shared with the StudioBridge flight command.
    const FAST: u8 = 64;

    fn bit(key: &str) -> u8 {
        match key.as_bytes() {
            [b'w' | b'W'] => 1,
            [b's' | b'S'] => 2,
            [b'a' | b'A'] => 4,
            [b'd' | b'D'] => 8,
            [b'q' | b'Q'] => 16,
            [b'e' | b'E'] => 32,
            _ => 0,
        }
    }

    pub(crate) fn is_direction(key: &str) -> bool {
        Self::bit(key) != 0
    }

    fn change(&mut self, key: &str, down: bool, fast: bool) -> Option<u8> {
        let bit = Self::bit(key);
        let mut next = self.0 & !Self::FAST;
        if down {
            next |= bit;
        } else {
            next &= !bit;
        }
        if next != 0 && fast {
            next |= Self::FAST;
        }
        if next == self.0 {
            return None;
        }
        self.0 = next;
        Some(next)
    }

    fn stop(&mut self) -> Option<u8> {
        (std::mem::take(&mut self.0) != 0).then_some(0)
    }
}

impl Studio {
    pub(crate) fn looking(&self) -> bool {
        matches!(self.drag, Some((MouseButton::Right, _)))
    }

    pub(crate) fn flight_input(&mut self, key: &str, down: bool, fast: bool) {
        if self.looking()
            && self.session.before_2d.is_none()
            && let Some(mask) = self.session.flight.change(key, down, fast)
        {
            self.session.context_click = None;
            self.viewport.post(json!({"op":"flight", "mask":mask, "speed":self.session.layout.speed()}));
        }
    }

    pub(crate) fn stop_flight(&mut self) {
        self.session.context_click = None;
        if self.looking() {
            self.drag = None;
        }
        if let Some(mask) = self.session.flight.stop() {
            self.viewport.post(json!({"op":"flight", "mask":mask}));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn chords_survive_repeat_and_individual_key_release() {
        let mut keys = Flight::default();
        assert_eq!(keys.change("w", true, false), Some(1));
        assert_eq!(keys.change("a", true, false), Some(5));
        for _ in 0..100 {
            assert_eq!(keys.change("a", true, false), None);
        }
        assert_eq!(keys.change("A", false, false), Some(1));
        assert_eq!(keys.change("d", true, false), Some(9));
        assert_eq!(keys.change("w", false, false), Some(8));
        assert_eq!(keys.change("d", false, false), Some(0));
        assert_eq!(keys.stop(), None);
    }

    #[test]
    fn shift_is_live_and_cancel_clears_every_axis() {
        let mut keys = Flight::default();
        assert_eq!(keys.change("", false, true), None);
        assert_eq!(keys.change("W", true, true), Some(65));
        assert_eq!(keys.change("s", true, true), Some(67));
        assert_eq!(keys.change("q", true, true), Some(83));
        assert_eq!(keys.change("", false, false), Some(19));
        assert_eq!(keys.change("q", false, false), Some(3));
        assert_eq!(keys.change("e", true, false), Some(35));
        assert_eq!(keys.change("", false, true), Some(99));
        assert_eq!(keys.stop(), Some(0));
        assert_eq!(keys.change("w", false, true), None);
        assert_eq!(keys.change("a", true, false), Some(4));
    }
}
