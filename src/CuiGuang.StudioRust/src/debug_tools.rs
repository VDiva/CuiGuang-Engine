use super::{LogEntry, Profile};
use std::collections::HashMap;

#[derive(Default, Clone, Copy, PartialEq, Eq)]
pub enum Filter {
    #[default]
    All,
    Errors,
    Diagnostics,
}

#[derive(Default)]
pub struct Console {
    pub query: String,
    pub filter: Filter,
    pub collapse: bool,
    pub total_errors: usize,
}

impl Console {
    pub fn visible<'a>(&self, logs: &'a [LogEntry]) -> Vec<(&'a LogEntry, usize)> {
        let query = self.query.trim().to_lowercase();
        let mut rows: Vec<(&LogEntry, usize)> = Vec::new();
        let mut seen = HashMap::new();
        for entry in logs.iter().rev() {
            if !(match self.filter {
                Filter::All => true,
                Filter::Errors => entry.failed,
                Filter::Diagnostics => entry.diagnostic,
            }) || !query.is_empty() && !entry.text.to_lowercase().contains(&query)
            {
                continue;
            }
            if self.collapse {
                let key = (&entry.text, entry.failed, entry.diagnostic, &entry.location);
                let index = *seen.entry(key).or_insert(rows.len());
                if index < rows.len() {
                    rows[index].1 += 1;
                    continue;
                }
            }
            rows.push((entry, 1));
        }
        rows
    }
}

pub fn diagnostic_summary(files: u64, total: usize, shown: usize, ms: f64) -> String {
    let limit = if total > shown {
        format!("（显示前 {shown} 条）")
    } else {
        String::new()
    };
    format!("已检查 {files} 个脚本    ·    共 {total} 条错误{limit}    ·    {ms:.0} ms")
}

impl Profile {
    // The bridge sends samples and their stage breakdown in chronological order.
    // Restrict selections to complete pairs, including on older bridge versions.
    pub fn peak(&self) -> Option<usize> {
        self.samples
            .iter()
            .take(self.timeline.len())
            .enumerate()
            .max_by(|a, b| a.1.total_cmp(b.1))
            .map(|(i, _)| i)
    }
    #[cfg(test)]
    pub fn slow_frame(&self, forward: bool) -> Option<usize> {
        self.over_budget(forward,25.)
    }
    pub fn over_budget(&self, forward:bool, limit:f64) -> Option<usize> {
        let n = self.samples.len().min(self.timeline.len());
        if n == 0 {
            return None;
        }
        let start = self.selected.unwrap_or(if forward { n - 1 } else { 0 });
        (1..=n)
            .map(|offset| {
                if forward {
                    (start + offset) % n
                } else {
                    (start + n - offset) % n
                }
            })
            .find(|&i| self.samples[i] > limit)
    }
    pub fn freeze(&mut self) {
        if self.selected.is_none() {
            self.selected = self.samples.len().min(self.timeline.len()).checked_sub(1);
        }
    }
    pub fn adjacent(&mut self, forward: bool) {
        let n = self.samples.len().min(self.timeline.len());
        if n == 0 {
            return;
        }
        let current = self.selected.unwrap_or(n - 1);
        self.selected = Some(if forward {
            (current + 1) % n
        } else {
            (current + n - 1) % n
        });
    }
    pub fn selected_summary(&self) -> Option<String> {
        let i = self.selected?;
        let f = self.timeline.get(i)?;
        let largest = [
            ("加载", f.step.loading),
            ("物理", f.step.physics),
            ("脚本与界面导航", f.step.scripts),
            ("动画", f.step.animation),
            ("组件", f.step.components),
            ("渲染提交", f.submit),
            ("呈现等待", f.present),
            ("编辑命令", f.extra.commands),
            ("辅助视口", f.extra.auxiliary),
        ]
        .into_iter()
        .max_by(|a, b| a.1.total_cmp(&b.1))?;
        Some(format!(
            "#{}  {:.2} ms   CPU 最长阶段  {} {:.2} ms",
            f.id,
            self.samples.get(i)?,
            largest.0,
            largest.1
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn frames(times: &[f64]) -> Profile {
        let timeline = times.iter().enumerate().map(|(i,_)|json!({
            "id":i+100, "simulation":3., "submit":8., "present":1.,
            "step":{"loading":0., "fixedPhysics":1., "scripts":1., "animation":1., "components":0.}
        })).collect::<Vec<_>>();
        serde_json::from_value(json!({
            "timeline":timeline, "samples":times, "mean":11., "p95":12., "simulation":3., "render":9.
        })).unwrap()
    }

    #[test]
    fn frozen_capture_survives_another_sample_and_slow_frame_wraps() {
        let mut p = frames(&[13., 32., 10., 27., 25.]);
        p.freeze();
        assert_eq!(p.selected, Some(4));
        p.adjacent(true);
        assert_eq!(p.selected, Some(0));
        p.adjacent(false);
        assert_eq!(p.selected, Some(4));
        p.selected = p.peak();
        p.freeze();
        p.merge(frames(&[1., 2.]));
        assert_eq!(p.selected, Some(1));
        assert!(p.selected_summary().unwrap().contains("渲染提交 8.00"));
        assert_eq!(p.slow_frame(false), Some(3));
        p.selected = p.slow_frame(true);
        assert_eq!(p.selected, Some(3));
        assert_eq!(p.slow_frame(true), Some(1));
        p.selected = None;
        p.merge(frames(&[1., 2.]));
        assert_eq!(p.samples, [1., 2.]);
        assert_eq!(p.slow_frame(true), None);
        assert_eq!(frames(&[]).slow_frame(false), None);
    }

    #[test]
    fn filter_and_group_preserve_location_severity_and_latest_order() {
        let message = |failed, line| LogEntry {
            failed,
            diagnostic: line > 0,
            text: "桥接 Foo".into(),
            location: (line > 0).then(|| ("A.cs".into(), line)),
        };
        let logs = [
            message(true, 2),
            message(false, 0),
            message(true, 3),
            message(true, 2),
            message(true, 0),
        ];
        let mut console = Console {
            collapse: true,
            query: "foo".into(),
            ..Default::default()
        };
        assert_eq!(console.visible(&logs).len(), 4);
        console.filter = Filter::Errors;
        assert_eq!(console.visible(&logs).len(), 3);
        console.filter = Filter::Diagnostics;
        let rows = console.visible(&logs);
        assert_eq!(rows.len(), 2);
        assert_eq!(rows[0].1, 2);
        assert_eq!(rows[0].0.location.as_ref().unwrap().1, 2);
        console.query = "不存在".into();
        assert!(console.visible(&logs).is_empty());
        assert!(diagnostic_summary(4, 71, 50, 2.).contains("共 71 条错误（显示前 50 条）"));
        assert!(!diagnostic_summary(4, 50, 50, 2.).contains("显示前"));
    }
}
