//! Inspector slider previews are local. Releasing the mouse commits one
//! property command to the document, so an entire drag undoes in one step.
use super::*;
use serde::Deserialize;

#[derive(Debug, Clone, Copy, Deserialize)]
pub struct Limits {
    pub min: f64,
    pub max: f64,
}

impl Limits {
    pub fn valid(&self) -> bool {
        self.min.is_finite()
            && self.max.is_finite()
            && self.min <= self.max
            && self.min >= -(f32::MAX as f64)
            && self.max <= f32::MAX as f64
    }

    pub fn fraction(self, text: &str) -> f32 {
        if !self.valid() || self.min == self.max {
            return 0.;
        }
        let Some(value) = text.parse::<f64>().ok().filter(|v| v.is_finite()) else {
            return 0.;
        };
        ((value - self.min) / (self.max - self.min)).clamp(0., 1.) as f32
    }

    fn sample(self, fraction: f64, integer: bool) -> Option<String> {
        if !self.valid() || !fraction.is_finite() {
            return None;
        }
        let t = fraction.clamp(0., 1.);
        let value = self.min * (1. - t) + self.max * t;
        if integer {
            return Some((value.round() as i32).to_string());
        }
        // Avoid noisy decimal tails while preserving precision on tiny ranges.
        let span = self.max - self.min;
        let value = if span > 0. && t > 0. && t < 1. {
            let scale = 10_f64.powf((4. - span.log10().ceil()).clamp(0., 38.));
            ((value * scale).round() / scale).clamp(self.min, self.max)
        } else {
            value
        };
        let result = value as f32;
        result
            .is_finite()
            .then(|| (if result == 0. { 0. } else { result }).to_string())
    }
}

pub struct Drag {
    pub object: usize,
    pub component: usize,
    pub field: usize,
    pub pointer: Pixels,
    pub left: Pixels,
    pub width: Pixels,
}

impl Drag {
    pub fn preview(&self, property: &document::Property) -> Option<String> {
        if self.width <= px(0.) {
            return None;
        }
        let fraction = (self.pointer - self.left) / self.width;
        property
            .range?
            .sample(fraction.into(), property.kind == "int")
    }
}

impl Studio {
    pub fn finish_slider(&mut self, pointer: Pixels) {
        let Some(mut drag) = self.session.slider.take() else {
            return;
        };
        if self.loading
            || self.saving
            || self.session.busy
            || self.session.playing
            || self.doc.id != drag.object
        {
            return;
        }
        drag.pointer = pointer;
        let Some(prop) = self
            .doc
            .nodes
            .get(drag.object)
            .and_then(|node| node.properties.get(drag.component))
            .and_then(|info| info.fields.get(drag.field))
        else {
            return;
        };
        let Some(value) = drag.preview(prop) else {
            return;
        };
        if prop.value.as_str() == Some(&value) {
            return;
        }
        self.request(json!({"op":"property","id":drag.object,"index":drag.component,"name":prop.name,"value":value}));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn inspector_slider_clamps_signed_values_and_rounds_integers() {
        let bounds = Limits {
            min: -2.5,
            max: 3.5,
        };
        assert_eq!(bounds.sample(-1., false).unwrap(), "-2.5");
        assert_eq!(bounds.sample(1.5, false).unwrap(), "3.5");
        assert_eq!(bounds.sample(0.5, false).unwrap(), "0.5");
        assert_eq!(bounds.fraction("0.5"), 0.5);
        let count = Limits { min: -2., max: 10. };
        assert_eq!(count.sample(0.3, true).unwrap(), "2");
        assert_eq!(count.sample(0.05, true).unwrap(), "-1");
    }
    #[test]
    fn inspector_slider_handles_tiny_limits_and_invalid_geometry() {
        let tiny = Limits {
            min: -0.000002,
            max: 0.000002,
        };
        assert_eq!(tiny.sample(0.75, false).unwrap(), "0.000001");
        assert!(tiny.sample(f64::NAN, false).is_none());
        assert_eq!(tiny.fraction("NaN"), 0.);
        assert!(!Limits { min: 1., max: -1. }.valid());
        assert!(
            !Limits {
                min: 0.,
                max: f64::INFINITY
            }
            .valid()
        );
        let fixed = Limits { min: 3., max: 3. };
        assert_eq!(fixed.fraction("3"), 0.);
        assert_eq!(fixed.sample(0.1, true).unwrap(), "3");
    }
}
