//! Hit testing uses the same GPU-projected segments as the tool visuals.
use super::Tool;

pub type Segment = [f32; 5];

// The bridge reports the drawn rectangle in physical pixels, followed by
// AnchoredPosition and the number of pixels per canvas unit.
#[derive(Clone, Copy, serde::Deserialize)]
pub struct UiRect(usize, f32, f32, f32, f32, f32, f32, f32);

#[derive(Clone, Copy)]
pub struct UiDrag {
    pub id: usize,
    origin: [f32; 2],
    units: f32,
}

impl UiRect {
    pub fn hit(self, id: usize, x: f32, y: f32, dpi: f32) -> Option<UiDrag> {
        let Self(owner, left, top, width, height, ax, ay, scale) = self;
        (owner == id
            && scale > 0.
            && (left..left + width).contains(&x)
            && (top..top + height).contains(&y))
        .then_some(UiDrag {
            id,
            origin: [ax, ay],
            units: dpi / scale,
        })
    }
}

impl UiDrag {
    pub fn position(self, dx: f32, dy: f32) -> [f32; 2] {
        [
            self.origin[0] + dx * self.units,
            self.origin[1] - dy * self.units,
        ]
    }
}

#[test]
fn canvas_drag_uses_logical_delta_and_rejects_stale_rects() {
    let rect: UiRect = serde_json::from_str("[4,10,20,100,60,2,6,0.75]").unwrap();
    assert!(rect.hit(5, 50., 45., 1.5).is_none());
    assert!(rect.hit(4, 50., 10., 1.5).is_none());
    let drag = rect.hit(4, 50., 45., 1.5).unwrap();
    assert_eq!(drag.position(10., 2.), [22., 2.]);
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Hit {
    Miss,
    Center,
    Axis(usize, [f32; 2]),
}

pub fn pick(segments: &[Segment], tool: Tool, lock: Option<usize>, x: f32, y: f32) -> Hit {
    let mut nearest = 64.;
    let mut hit = Hit::Miss;
    let mut preferred = None;
    for &[ax, ay, bx, by, axis] in segments {
        if !(0.0..=2.0).contains(&axis) {
            continue;
        }
        let axis = axis as usize;
        if lock.is_some_and(|n| n != axis) {
            continue;
        }
        let dx = bx - ax;
        let dy = by - ay;
        let square = dx * dx + dy * dy;
        if square < 0.01 {
            continue;
        }
        let p = x - ax;
        let q = y - ay;
        if lock.is_none() && tool != Tool::Rotate && p * p + q * q < 25. {
            return Hit::Center;
        }
        let t = ((dx * p + dy * q) / square).clamp(0., 1.);
        let distance = (p - t * dx).powi(2) + (q - t * dy).powi(2);
        let tangent = Hit::Axis(axis, [dx / square.sqrt(), dy / square.sqrt()]);
        if lock.is_some() && tool != Tool::Rotate && preferred.is_none() {
            preferred = Some(tangent);
        }
        if distance <= nearest {
            nearest = distance;
            hit = tangent;
        }
    }
    if hit == Hit::Miss
        && let Some(axis) = lock
    {
        return preferred.unwrap_or(Hit::Axis(
            axis,
            if axis == 1 && tool == Tool::Move {
                [0., -1.]
            } else {
                [1., 0.]
            },
        ));
    }
    hit
}

impl Hit {
    pub fn project(self, tool: Tool, dx: f32, dy: f32) -> Option<(Option<usize>, f32, f32)> {
        match self {
            Hit::Miss => None,
            Hit::Center => Some((None, dx, -dy)),
            Hit::Axis(axis, [x, y]) => {
                // Screen y increases downwards. Project onto the tangent as
                // drawn, including foreshortened axes and rotation arcs.
                let delta = dx * x + dy * y;
                Some((
                    Some(axis),
                    delta,
                    if tool == Tool::Scale { 0. } else { delta },
                ))
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const SEGMENTS: &[Segment] = &[
        [40., 50., 100., 50., 0.],
        [40., 50., 40., 10., 1.],
        [40., 50., 10., 90., 2.],
    ];
    #[test]
    fn click_near_handle_uses_nearest_segment_but_empty_space_is_inert() {
        assert_eq!(
            pick(SEGMENTS, Tool::Move, None, 63., 53.),
            Hit::Axis(0, [1., 0.])
        );
        assert_eq!(pick(SEGMENTS, Tool::Move, None, 40., 50.), Hit::Center);
        assert_eq!(pick(SEGMENTS, Tool::Move, None, 109., 50.), Hit::Miss);
        assert_eq!(
            pick(SEGMENTS, Tool::Move, None, 40., 12.).project(Tool::Move, 20., -18.),
            Some((Some(1), 18., 18.))
        );
        assert_eq!(
            pick(SEGMENTS, Tool::Move, Some(0), 40., 12.),
            Hit::Axis(0, [1., 0.])
        );
    }

    #[test]
    fn diagonal_handle_and_rotation_use_screen_tangent() {
        let hit = pick(SEGMENTS, Tool::Rotate, None, 13., 86.);
        assert_eq!(
            hit.project(Tool::Rotate, -6., 8.),
            Some((Some(2), 10., 10.))
        );
        assert_eq!(hit.project(Tool::Scale, 6., -8.), Some((Some(2), -10., 0.)));
    }
}
