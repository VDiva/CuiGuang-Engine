//! On-demand motion benchmark. In this mode the bridge emits one stats message
//! per successful Present. Each acknowledgement drives exactly one input step.
use super::*;
use std::{f32::consts::TAU, fmt::Write, time::Instant};

const WARMUP: usize = 30;
const FRAMES: usize = 180;
const PERIOD: usize = WARMUP + FRAMES;

pub struct Motion {
    folder: PathBuf,
    previous: Option<Instant>,
    dimensions: Option<(u64, u64)>,
    count: usize,
    samples: Vec<f64>,
}

impl Motion {
    pub fn new(folder: PathBuf) -> Self {
        std::fs::create_dir_all(&folder).expect("无法创建测试目录");
        Self {
            folder,
            previous: None,
            dimensions: None,
            count: 0,
            samples: Vec::with_capacity(2 * FRAMES),
        }
    }

    fn fail(&self, error: &str) -> ! {
        let _ = std::fs::write(self.folder.join("error.txt"), error);
        std::process::exit(2);
    }

    pub fn update(mut self, s: &mut Studio, stats: Option<(u64, u64)>, cx: &mut Context<Studio>) {
        if s.failed {
            self.fail(&s.status);
        }
        let Some(dimensions) = stats else {
            s.benchmark = Some(self);
            return;
        };
        if *self.dimensions.get_or_insert(dimensions) != dimensions
            || s.live
            || s.doc.nodes.is_empty()
        {
            self.fail("视口或场景在测试过程中改变。");
        }
        // First ack belongs to the initial static scene, not a motion sample.
        let now = Instant::now();
        if let Some(previous) = self.previous.replace(now) {
            if self.count % PERIOD >= WARMUP {
                self.samples.push((now - previous).as_secs_f64() * 1000.);
            }
            self.count += 1;
        }
        if self.count == 2 * PERIOD {
            let (width, height) = dimensions;
            let mut summary = format!(
                "{} | {} | {}x{} | {} warmup + {} measured per phase\n",
                s.doc.name, s.doc.device, width, height, WARMUP, FRAMES
            );
            let mut csv = String::from("phase,frame,ms\n");
            for (name, times) in ["Camera", "Transform"]
                .into_iter()
                .zip(self.samples.chunks_exact(FRAMES))
            {
                writeln!(summary, "{name} {}", metrics(times)).unwrap();
                for (i, elapsed) in times.iter().enumerate() {
                    writeln!(csv, "{name},{},{elapsed:.6}", i + 1).unwrap();
                }
            }
            std::fs::write(self.folder.join("frames.csv"), csv).unwrap();
            std::fs::write(self.folder.join("motion.txt"), summary).unwrap();
            cx.quit();
            return;
        }

        if self.count == 0 {
            s.drag = Some((MouseButton::Right, Default::default()));
        } else if self.count == PERIOD {
            s.drag = None;
            s.scrub = Some(Scrub {
                axis: 0,
                before: s.doc.nodes[s.doc.id].state,
                start: 0.,
                changed: true,
            });
        }
        let (button, position) = pointer(self.count);
        s.apply_motion(
            &MouseMoveEvent {
                position,
                pressed_button: Some(button),
                ..Default::default()
            },
            cx,
        );
        s.benchmark = Some(self);
    }
}

fn pointer(count: usize) -> (MouseButton, Point<Pixels>) {
    let i = count % PERIOD + 1;
    let angle = if i == PERIOD {
        0.
    } else {
        TAU * i as f32 / PERIOD as f32
    };
    if count < PERIOD {
        (
            MouseButton::Right,
            gpui::point(px(48. * angle.sin()), px(12. * (2. * angle).sin())),
        )
    } else {
        (
            MouseButton::Left,
            gpui::point(px(36. * angle.sin()), px(0.)),
        )
    }
}

fn metrics(times: &[f64]) -> String {
    let mut sorted = times.to_vec();
    sorted.sort_unstable_by(f64::total_cmp);
    let n = times.len();
    let mean = times.iter().sum::<f64>() / n as f64;
    format!(
        "{:.2} FPS, mean {mean:.3} ms, p95 {:.3} ms, max {:.3} ms, >25ms {}/{n}",
        1000. / mean,
        sorted[(n * 95).div_ceil(100) - 1],
        sorted[n - 1],
        times.iter().filter(|&&t| t > 25.).count()
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn reports_nearest_rank_and_strict_threshold() {
        let mut times = [10.; 20];
        times[0] = 25.;
        times[1] = 35.;
        assert_eq!(
            metrics(&times),
            "83.33 FPS, mean 12.000 ms, p95 25.000 ms, max 35.000 ms, >25ms 1/20"
        );
    }
    #[test]
    fn each_drag_ends_at_the_original_position() {
        assert_eq!(
            pointer(PERIOD - 1),
            (MouseButton::Right, Default::default())
        );
        assert_eq!(
            pointer(2 * PERIOD - 1),
            (MouseButton::Left, Default::default())
        );
    }
}
