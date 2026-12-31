//! Hit testing uses the same GPU-projected segments as the tool visuals.
use super::Tool;

pub type Segment = [f32; 5];

type Clip = [f32; 4];

// The widget's visible plane can differ from the parent's movement plane.
// Keep the complete projected basis from pointer-down throughout the drag.
#[derive(Clone, Copy, serde::Deserialize)]
pub struct UiRect {
    id: usize,
    anchored: bool,
    origin: [f32; 3],
    size: [f32; 2],
    plane: [Clip; 3],
    pivot: Clip,
    axes: [Clip; 3],
}

#[derive(Clone, Copy)]
pub struct UiDrag {
    pub id: usize,
    pub anchored: bool,
    rect: UiRect,
    start: [f32; 2],
    axis: Option<usize>,
    dpi: f32,
}

impl UiRect {
    fn project(&self, [x, y]: [f32; 2], p: Clip) -> [f32; 2] {
        [
            p[0] - (2. * x / self.size[0] - 1.) * p[3],
            p[1] - (1. - 2. * y / self.size[1]) * p[3],
        ]
    }

    fn intersect(&self, pixel: [f32; 2], [o, x, y]: [Clip; 3]) -> Option<[f32; 2]> {
        let [a, b] = self.project(pixel, x);
        let [c, d] = self.project(pixel, y);
        let [p, q] = self.project(pixel, o);
        let det = a * d - b * c;
        let u = (q * c - p * d) / det;
        let v = (p * b - q * a) / det;
        let z = o[2] + u * x[2] + v * y[2];
        let w = o[3] + u * x[3] + v * y[3];
        (w > 0. && (0. ..=w).contains(&z) && u.is_finite() && v.is_finite()).then_some([u, v])
    }

    pub fn hit(self, id: usize, x: f32, y: f32, dpi: f32, handle: Hit) -> Option<UiDrag> {
        if self.id != id {
            return None;
        }
        let start = [x, y];
        let axis = match handle {
            Hit::Axis(i, _) => Some(i),
            Hit::Center => None,
            Hit::Miss => {
                let [u, v] = self.intersect(start, self.plane)?;
                if !(0. ..1.).contains(&u) || !(0. ..1.).contains(&v) {
                    return None;
                }
                None
            }
        };
        Some(UiDrag {
            id,
            anchored: self.anchored,
            rect: self,
            start,
            dpi,
            axis,
        })
    }
}

impl UiDrag {
    pub fn position(self, dx: f32, dy: f32, step: f32) -> Option<[f32; 3]> {
        let rect = self.rect;
        let mut result = rect.origin;
        let snap = |v: f32| {
            if step > 0. {
                (v / step).round() * step
            } else {
                v
            }
        };
        let dx = dx * self.dpi;
        let dy = dy * self.dpi;
        if let Some(i) = self.axis {
            // Project the pointer delta onto the screen tangent of this axis,
            // then undo its perspective divide at the new position.
            let p = rect.pivot;
            let axis = rect.axes[i];
            let tx = (axis[0] - p[0] * axis[3] / p[3]) * rect.size[0] * 0.5;
            let ty = (p[1] * axis[3] / p[3] - axis[1]) * rect.size[1] * 0.5;
            let along = (dx * tx + dy * ty) / (tx * tx + ty * ty);
            let delta = along * p[3] / (1. - along * axis[3]);
            if p[3] + delta * axis[3] <= 0. {
                return None;
            }
            result[i] = snap(result[i] + delta);
        } else {
            let plane = [rect.pivot, rect.axes[0], rect.axes[1]];
            let start = rect.intersect(self.start, plane)?;
            let end = rect.intersect([self.start[0] + dx, self.start[1] + dy], plane)?;
            for i in 0..2 {
                result[i] = snap(result[i] + (end[i] - start[i]));
            }
        }
        result.iter().all(|v| v.is_finite()).then_some(result)
    }
}

#[test]
fn canvas_drag_uses_logical_delta_and_rejects_stale_rects() {
    let mut rect: UiRect = serde_json::from_str(
        r#"{
        "id":4, "anchored":true, "origin":[2,6,1], "size":[200,200],
        "plane":[[-0.9,0.8,0.5,1],[1,0,0,0],[0,-0.6,0,0]],
        "pivot":[0,0,0.5,1],"axes":[[0.0075,0,0,0],[0,0.0075,0,0],[0.1,0,0,0]]
    }"#,
    )
    .unwrap();
    assert!(rect.hit(5, 50., 45., 1.5, Hit::Miss).is_none());
    assert!(rect.hit(4, 50., 10., 1.5, Hit::Miss).is_none());
    let drag = rect.hit(4, 50., 45., 1.5, Hit::Miss).unwrap();
    assert_eq!(drag.position(10., 2., 0.1), Some([22., 2., 1.]));
    let z = rect.hit(4, 50., 45., 1., Hit::Axis(2, [1., 0.])).unwrap();
    assert_eq!(z.position(30., 2., 0.), Some([2., 6., 4.]));
    rect.axes[0] = [0.1, 0., 0., 0.1];
    let tilt = rect.hit(4, 100., 100., 1., Hit::Center).unwrap();
    assert_eq!(tilt.position(50., 0., 0.1), Some([12., 6., 1.]));
    assert_eq!(tilt.position(100., 0., 0.), None);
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
