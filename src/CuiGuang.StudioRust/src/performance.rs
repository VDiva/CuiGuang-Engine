use super::*;
use serde::{Deserialize, Serialize};

#[derive(Default)]
pub struct Controls {
    pub inspection: Option<Inspection>,
    pub diagnostics: Option<DiagnosticPage>,
    pub compare: Option<Baseline>,
    pub armed: Option<i32>,
    pub last_seen: Option<i32>,
    pub threshold: usize,
}

#[derive(Deserialize)]
pub struct DiagnosticPage {
    pub section: String,
    pub page: usize,
    pub pages: usize,
    pub address: Option<String>,
    pub summary: String,
    pub rows: Vec<DiagnosticRow>,
}

#[derive(Deserialize)]
pub struct DiagnosticRow {
    pub title: String,
    pub id: Option<usize>,
    pub key: Option<u64>,
    pub address: Option<String>,
    pub pinned: bool,
}

#[derive(Deserialize)]
pub struct Inspection {
    pub summary: String,
    pub revision: i64,
    pub findings: Vec<Finding>,
}

#[derive(Deserialize)]
pub struct Finding {
    pub id: usize,
    pub key: u64,
    pub name: String,
    pub group: String,
    pub detail: String,
    pub lod: bool,
}

impl Controls {
    pub fn limit(&self) -> f64 {
        [25., 1000. / 60., 1000. / 90., 1000. / 120., 1000. / 30.][self.threshold]
    }
    pub fn next_limit(&mut self) {
        self.threshold = (self.threshold + 1) % 5;
    }
    // Each incoming window overlaps the previous one. Arming an already open
    // profiler must skip existing peaks and leave room for the following frames.
    pub(super) fn capture(&mut self, p: &mut Profile) {
        let Some(mut after) = self.armed else { return };
        // A device reset may restart the renderer's frame counter.
        if p.timeline.last().is_some_and(|f| f.id < after) {
            after = -1;
            self.armed = Some(after);
        }
        let n = p.timeline.len().min(p.samples.len()).saturating_sub(4);
        let Some(i) = (0..n).find(|&i| p.timeline[i].id > after && p.samples[i] > self.limit())
        else {
            return;
        };
        p.selected = Some(i);
        self.armed = None;
    }
}

#[derive(Default, Serialize, Deserialize)]
#[serde(default)]
pub struct Extra {
    pub commands: f64,
    pub command: Option<String>,
    pub longest: f64,
    pub auxiliary: f64,
    pub untracked: f64,
    pub gen0: u32,
    pub gen1: u32,
    pub gen2: u32,
    pub pending: u32,
    #[serde(rename = "callbackMs")]
    pub callback_ms: f64,
}

#[derive(Default, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct StepDetail {
    pub nav_plans: u32,
    pub nav_ms: f64,
    pub nav_expanded: u32,
    pub layout_passes: u32,
    pub layout_ms: f64,
    pub blueprint_nodes: u32,
    pub blueprint_ms: f64,
    pub blueprint_hot_node: Option<String>,
    pub blueprint_hot_ms: f64,
}

#[derive(Default, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub struct DrawDetail {
    pub scene_sync_ms: Option<f64>,
    pub visibility_ms: f64,
    pub sort_ms: f64,
    pub shadow_candidates_ms: f64,
    pub instance_upload_ms: f64,
    pub shadow_candidates: u32,
    pub static_instance_reuses: u32,
    pub instance_upload_bytes: u64,
    pub pose_uploads: u32,
    pub pose_upload_bytes: u64,
    pub local_shadow_tests: u32,
    pub instance_uploads: u32,
    pub atlas_bytes: u64,
    pub capture_updates: u32,
}

impl DrawDetail {
    pub fn render_cpu(&self) -> Option<String> {
        Some(format!(
            "渲染 CPU    场景同步 {:.3} ms    可见性 {:.3} ms    排序 {:.3} ms    阴影候选 {} 个 / {:.3} ms    实例写入 {} B / {:.3} ms    复用 {} 个",
            self.scene_sync_ms?,
            self.visibility_ms,
            self.sort_ms,
            self.shadow_candidates,
            self.shadow_candidates_ms,
            self.instance_upload_bytes,
            self.instance_upload_ms,
            self.static_instance_reuses
        ))
    }
}

impl Profile {
    pub fn write_render_frames(&self) -> std::io::Result<std::path::PathBuf> {
        use std::io::Write;
        let path = std::env::temp_dir().join(format!(
            "CuiGuang-render-{}.csv",
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap_or_default()
                .as_nanos()
        ));
        let mut file = std::io::BufWriter::new(std::fs::File::create_new(&path)?);
        writeln!(
            file,
            "frame,submission_ms,scene_sync_ms,visibility_ms,sort_ms,shadow_candidates_ms,instance_upload_ms,shadow_candidates,static_instance_reuses,instance_upload_bytes"
        )?;
        for frame in &self.timeline {
            write!(file, "{},{}", frame.id, frame.submit)?;
            if let Some(r) = &frame.render_stats
                && let Some(sync) = r.detail.scene_sync_ms
            {
                let d = &r.detail;
                writeln!(
                    file,
                    ",{sync},{},{},{},{},{},{},{}",
                    d.visibility_ms,
                    d.sort_ms,
                    d.shadow_candidates_ms,
                    d.instance_upload_ms,
                    d.shadow_candidates,
                    d.static_instance_reuses,
                    d.instance_upload_bytes
                )?;
            } else {
                writeln!(file, ",,,,,,,,")?;
            }
        }
        file.flush()?;
        Ok(path)
    }
}

#[derive(Serialize, Deserialize)]
pub struct Memory {
    managed: u64,
    audio: u64,
    cached: u64,
    entries: u64,
}

pub const EXTRA_COLUMNS: &str = ",step_bytes,commands_ms,longest_command_ms,auxiliary_ms,untracked_ms,gc0,gc1,gc2,pending_callbacks,callback_peak_ms,nav_plans,nav_ms,nav_expanded,layout_passes,layout_ms,blueprint_nodes,blueprint_ms,blueprint_hot_ms,draw_calls,instances,pose_uploads,pose_bytes,instance_uploads,shadow_tests,atlas_bytes,capture_updates,gpu_setup_ms,gpu_geometry_ms,gpu_lighting_ms,gpu_sky_ms,gpu_captures_ms";

impl FrameSample {
    pub fn csv_details(&self) -> String {
        let e = &self.extra;
        let s = &self.step.detail;
        let mut values = vec![
            self.step_bytes.map(|b| b.to_string()).unwrap_or_default(),
            e.commands.to_string(),
            e.longest.to_string(),
            e.auxiliary.to_string(),
            e.untracked.to_string(),
            e.gen0.to_string(),
            e.gen1.to_string(),
            e.gen2.to_string(),
            e.pending.to_string(),
            e.callback_ms.to_string(),
            s.nav_plans.to_string(),
            s.nav_ms.to_string(),
            s.nav_expanded.to_string(),
            s.layout_passes.to_string(),
            s.layout_ms.to_string(),
            s.blueprint_nodes.to_string(),
            s.blueprint_ms.to_string(),
            s.blueprint_hot_ms.to_string(),
        ];
        if let Some(r) = &self.render_stats {
            let d = &r.detail;
            values.extend([
                r.draw_calls.to_string(),
                r.instanced_objects.to_string(),
                d.pose_uploads.to_string(),
                d.pose_upload_bytes.to_string(),
                d.instance_uploads.to_string(),
                d.local_shadow_tests.to_string(),
                d.atlas_bytes.to_string(),
                d.capture_updates.to_string(),
            ]);
        } else {
            values.resize(26, String::new());
        }
        if let Some(t) = &self.gpu {
            values.extend(
                [
                    t.scene_setup_and_reflections,
                    t.geometry,
                    t.deferred_lighting,
                    t.sky_and_opaque_passes,
                    t.captures,
                ]
                .map(|n| n.map(|v| v.to_string()).unwrap_or_default()),
            );
        } else {
            values.resize(31, String::new());
        }
        format!(",{}", values.join(","))
    }

    pub fn breakdown(&self) -> String {
        let s = &self.step.detail;
        let e = &self.extra;
        let mut text = format!(
            "寻路 {} 次 {:.2} ms（展开 {}）    布局 {} 次 {:.2} ms    蓝图 {} 节点 {:.2} ms",
            s.nav_plans,
            s.nav_ms,
            s.nav_expanded,
            s.layout_passes,
            s.layout_ms,
            s.blueprint_nodes,
            s.blueprint_ms
        );
        if let Some(hot) = &s.blueprint_hot_node {
            text += &format!("    最慢 {hot} {:.3} ms", s.blueprint_hot_ms);
        }
        text += &format!("    命令 {:.2} ms", e.commands);
        if let Some(op) = &e.command {
            text += &format!("（{op} {:.2} ms）", e.longest);
        }
        text += &format!(
            "    辅助视口 {:.2} ms    未归类 {:.2} ms    GC {}/{}/{}    回调积压 {}    最长 {:.2} ms",
            e.auxiliary, e.untracked, e.gen0, e.gen1, e.gen2, e.pending, e.callback_ms
        );
        text
    }
}

fn mib(bytes: u64) -> f64 {
    bytes as f64 / 1048576.
}
fn amount(bytes: Option<u64>) -> String {
    bytes
        .map(|n| format!("{:.1}", mib(n)))
        .unwrap_or_else(|| "—".into())
}

pub struct Baseline {
    pub scene: String,
    pub data: Profile,
}

impl Profile {
    pub fn memory_text(&self) -> Option<String> {
        let m = self.memory.as_ref()?;
        let r = self.resources.as_ref();
        let atlas = self
            .timeline
            .last()?
            .render_stats
            .as_ref()
            .map(|r| r.detail.atlas_bytes);
        Some(format!(
            "内存概况（MiB）    托管 {:.1}    资源缓存 {:.1}（{} 项）    WAV 缓存 {:.1}    图集 {}    GPU 网格 {}    贴图 {}    渲染目标 {}",
            mib(m.managed),
            mib(m.cached),
            m.entries,
            mib(m.audio),
            amount(atlas),
            amount(r.and_then(|v| v.geometry_bytes)),
            amount(r.and_then(|v| v.texture_bytes)),
            amount(r.and_then(|v| v.target_bytes))
        ))
    }

    pub fn compare_text(&self, scene: &str, base: &Baseline) -> String {
        let old = &base.data;
        let label = if base.scene != scene || old.configuration != self.configuration {
            " · 场景或配置不同"
        } else if old.configuration.is_none() {
            " · 缺少配置记录"
        } else {
            ""
        };
        let mut text = format!(
            "对比 {}{}    P95 {:+.2} ms    平均 {:+.2} ms",
            base.scene,
            label,
            self.p95 - old.p95,
            self.mean - old.mean
        );
        let avg = |p: &Profile| {
            let mut bytes = 0.;
            let mut n = 0;
            for b in p.timeline.iter().filter_map(|f| f.step_bytes) {
                bytes += b as f64;
                n += 1;
            }
            (n > 0).then(|| bytes / n as f64)
        };
        if let (Some(a), Some(b)) = (avg(self), avg(old)) {
            text += &format!("    模拟分配 {:+.0} B/步", a - b);
        }
        if let (Some(a), Some(b)) = (&self.memory, &old.memory) {
            text += &format!(
                "    托管 {:+.1} MiB    WAV {:+.1} MiB    资源缓存 {:+.1} MiB",
                mib(a.managed) - mib(b.managed),
                mib(a.audio) - mib(b.audio),
                mib(a.cached) - mib(b.cached)
            );
        }
        if let (Some(a), Some(b)) = (&self.resources, &old.resources) {
            text += &format!(
                "    GPU 估计 {:+.1} MiB",
                mib(a.estimated_bytes) - mib(b.estimated_bytes)
            );
        }
        text
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn warm_capture_and_extended_csv() {
        let mut p:Profile=serde_json::from_value(json!({
            "samples":[41.,22.,19.,12.,13.,12.,13.],"mean":19.,"p95":41.,"simulation":2.,"render":12.,
            "timeline":(0..7).map(|id|json!({"id":id,"simulation":2.,"submit":4.,"present":8.,
              "step":{"loading":0.,"fixedPhysics":0.,"scripts":0.,"animation":0.,"components":2.,"navPlans":512},
              "extra":{"commands":1.5,"command":"undo"}})).collect::<Vec<_>>()
        })).unwrap();
        let mut c = Controls {
            armed: Some(0),
            ..Default::default()
        };
        c.capture(&mut p);
        assert!(p.selected.is_none());
        c.next_limit();
        c.capture(&mut p);
        assert_eq!(p.selected, Some(1));
        assert!(c.armed.is_none());
        assert_eq!(p.timeline[0].step.detail.nav_plans, 512);
        p.timeline[0].render_stats=Some(serde_json::from_value(json!({
            "Entities":4,"TransformUpdates":0,"NormalUpdates":0,"InstancedObjects":4,"DrawCalls":1,
            "SceneSyncMs":0.1,"VisibilityMs":0.5,"SortMs":0.2,"ShadowCandidatesMs":0.25,"InstanceUploadMs":0.04,
            "ShadowCandidates":4,"StaticInstanceReuses":3,"InstanceUploadBytes":144
        })).unwrap());
        let path = p.write_render_frames().unwrap();
        let csv = std::fs::read_to_string(&path).unwrap();
        assert!(csv.lines().all(|row| row.split(',').count() == 10));
        assert_eq!(
            csv.lines().nth(1),
            Some("0,4,0.1,0.5,0.2,0.25,0.04,4,3,144")
        );
        std::fs::remove_file(path).unwrap();
        for extended in [false, true] {
            let path = p.write_frames(extended).unwrap();
            let csv = std::fs::read_to_string(&path).unwrap();
            assert!(
                csv.lines()
                    .all(|line| line.split(',').count() == if extended { 47 } else { 16 })
            );
            std::fs::remove_file(path).unwrap();
        }
    }
}
