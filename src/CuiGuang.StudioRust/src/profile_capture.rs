use super::*;
use std::{
    fs::File,
    io::{Read, Write},
    path::Path,
};

const LIMIT: u64 = 2 * 1024 * 1024;

pub struct Review {
    pub scene: String,
    pub file: PathBuf,
    live: Option<Profile>,
}

#[derive(serde::Deserialize)]
struct Capture {
    format: String,
    scene: String,
    selected: Option<usize>,
    data: Profile,
}

fn encode(profile: &Profile, scene: &str) -> Result<Vec<u8>, String> {
    if profile.samples.is_empty() || profile.timeline.len() != profile.samples.len() {
        return Err("等待采集到完整帧后再保存。".into());
    }
    // Serialize at button press. Sampling can continue while the native dialog is open.
    serde_json::to_vec(&json!({
        "format":"CuiGuang.Profile.1", "scene":scene, "selected":profile.selected, "data":profile
    }))
    .map_err(|e| e.to_string())
}

fn save(path: &Path, data: &[u8]) -> Result<(), String> {
    let mut file = File::create_new(path).map_err(|error| {
        if error.kind() == std::io::ErrorKind::AlreadyExists {
            "已有同名快照，请使用新文件名。".to_string()
        } else {
            error.to_string()
        }
    })?;
    file.write_all(data)
        .and_then(|_| file.flush())
        .map_err(|e| e.to_string())
}

fn load(path: &Path) -> Result<Capture, String> {
    if !path
        .extension()
        .is_some_and(|ext| ext.eq_ignore_ascii_case("cgprofile"))
    {
        return Err("请选择 .cgprofile 帧快照。".into());
    }
    let file = File::open(path).map_err(|error| error.to_string())?;
    let mut bytes = Vec::new();
    file.take(LIMIT + 1)
        .read_to_end(&mut bytes)
        .map_err(|error| error.to_string())?;
    if bytes.len() as u64 > LIMIT {
        return Err("帧快照超过 2 MiB。".into());
    }
    let mut capture = serde_json::from_slice::<Capture>(&bytes).map_err(|_| "帧快照已损坏。")?;
    let p = &mut capture.data;
    let n = p.samples.len();
    let valid = |t: f64| t.is_finite() && (0.0..=86_400_000.).contains(&t);
    if capture.format != "CuiGuang.Profile.1"
        || !(1..=120).contains(&n)
        || p.timeline.len() != n
        || capture.selected.is_some_and(|i| i >= n)
        || capture.scene.len() > 4096
        || capture.scene.contains(char::is_control)
        || p.configuration.as_ref().is_some_and(|s| s.len() > 4096)
        || p.timeline
            .windows(2)
            .any(|frames| frames[0].id >= frames[1].id)
        || !p.samples.iter().copied().all(valid)
        || ![p.mean, p.p95, p.render, p.simulation]
            .into_iter()
            .all(valid)
        || p.timeline.iter().any(|f| {
            ![
                f.simulation,
                f.submit,
                f.present,
                f.step.loading,
                f.step.scripts,
                f.step.physics,
                f.step.animation,
                f.step.components,
                f.step.detail.nav_ms,
                f.step.detail.layout_ms,
                f.step.detail.blueprint_ms,
                f.step.detail.blueprint_hot_ms,
                f.extra.commands,
                f.extra.longest,
                f.extra.auxiliary,
                f.extra.untracked,
                f.extra.callback_ms,
            ]
            .into_iter()
            .all(valid)
                || f.extra.command.as_ref().is_some_and(|s| s.len() > 256)
                || f.step.detail.blueprint_hot_node.as_ref().is_some_and(|s| s.len() > 4096)
        })
    {
        return Err("帧快照的版本、帧号或耗时无效。".into());
    }
    p.selected = capture.selected.or_else(|| p.peak());
    Ok(capture)
}

impl Session {
    fn open_review(&mut self, file: PathBuf, capture: Capture) {
        // Reopening a second snapshot must keep the original live selection available.
        let live = if let Some(old) = self.review.take() {
            old.live
        } else {
            self.profile.take()
        };
        self.review = Some(Review {
            scene: capture.scene,
            file,
            live,
        });
        self.profile = Some(capture.data);
    }
    pub fn close_review(&mut self) {
        if let Some(review) = self.review.take() {
            self.profile = review.live;
        }
    }
}

impl Studio {
    pub fn save_profile(&mut self, cx: &mut Context<Self>) {
        let Some(p) = self.session.profile.as_ref() else {
            return;
        };
        let scene = self
            .session
            .review
            .as_ref()
            .map_or(&self.doc.name, |r| &r.scene);
        let data = match encode(p, scene) {
            Ok(data) => data,
            Err(error) => {
                self.error(error);
                cx.notify();
                return;
            }
        };
        let folder = if self.doc.project_root.is_dir() {
            self.doc.project_root.clone()
        } else {
            std::env::current_dir().unwrap_or_default()
        };
        let name = format!(
            "Frames-{}.cgprofile",
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap_or_default()
                .as_millis()
        );
        let prompt = cx.prompt_for_new_path(&folder, Some(&name));
        cx.spawn(async move |this, cx| {
            let mut path = match prompt.await {
                Ok(Ok(Some(path))) => path,
                Ok(Err(error)) => {
                    let _ = this.update(cx, |s, cx| {
                        s.error(format!("无法选择保存位置  {error}"));
                        cx.notify();
                    });
                    return;
                }
                _ => return,
            };
            path.set_extension("cgprofile");
            let dest = path.clone();
            let result = cx
                .background_executor()
                .spawn(async move { save(&dest, &data) })
                .await;
            let _ = this.update(cx, |s, cx| {
                match result {
                    Ok(()) => s.log(format!("已保存帧快照  {}", path.display())),
                    Err(error) => s.error(format!("保存快照失败  {error}")),
                }
                cx.notify();
            });
        })
        .detach();
    }

    pub fn open_profile(&mut self, cx: &mut Context<Self>) {
        self.pick_profile(false,cx);
    }

    pub fn pick_profile(&mut self, compare:bool,cx: &mut Context<Self>) {
        let prompt = cx.prompt_for_paths(gpui::PathPromptOptions {
            files: true,
            directories: false,
            multiple: false,
            prompt: Some(if compare {"选择对比基线 (.cgprofile)"} else {"打开帧快照 (.cgprofile)"}.into()),
        });
        let document = self.doc.path.clone();
        cx.spawn(async move |this, cx| {
            let path = match prompt.await {
                Ok(Ok(Some(mut paths))) if !paths.is_empty() => paths.remove(0),
                Ok(Err(error)) => {
                    let _ = this.update(cx, |s, cx| {
                        s.error(format!("无法选择帧快照  {error}"));
                        cx.notify();
                    });
                    return;
                }
                _ => return,
            };
            let src = path.clone();
            let result = cx
                .background_executor()
                .spawn(async move { load(&src) })
                .await;
            let _ = this.update(cx, |s, cx| {
                if !s.session.profiling || s.doc.path != document {
                    return;
                }
                match result {
                    Ok(capture) if compare => {
                        s.session.perf.compare=Some(performance::Baseline{scene:capture.scene,data:capture.data});
                    }
                    Ok(capture) => {
                        s.session.perf.armed=None;
                        s.session.perf.inspection=None;
                        s.session.perf.diagnostics=None;
                        s.viewport.post(json!({"op":"profile","value":false}));
                        s.log(format!(
                            "正在回看 {}  ·  共 {} 帧",
                            path.display(),
                            capture.data.timeline.len()
                        ));
                        s.session.open_review(path, capture);
                    }
                    Err(error) => s.error(format!("打开快照失败  {error}")),
                }
                cx.notify();
            });
        })
        .detach();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn preserve_selection_allocations_and_live_capture_without_overwrite() {
        let mut profile:Profile=serde_json::from_value(json!({
            "samples":[13.,41.],"mean":27.,"p95":41.,"simulation":3.,"render":9.,
            "timeline":[
                {"id":100,"stepBytes":1024,"simulation":3.,"submit":1.,"present":1.,"step":{"loading":0.,"fixedPhysics":1.,"scripts":1.,"animation":1.,"components":0.}},
                {"id":101,"simulation":3.,"submit":1.,"present":1.,"step":{"loading":0.,"fixedPhysics":1.,"scripts":1.,"animation":1.,"components":0.}}
            ]
        })).unwrap();
        profile.selected = Some(0);
        let path = std::env::temp_dir().join(format!(
            "studio-capture-{}-{}.cgprofile",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        save(&path, &encode(&profile, "小岛").unwrap()).unwrap();
        assert!(save(&path, b"bad").is_err());
        profile.selected = Some(1);
        let mut session = Session {
            profile: Some(profile),
            ..Default::default()
        };
        session.open_review(path.clone(), load(&path).unwrap());
        session.open_review(path.clone(), load(&path).unwrap());
        let reopened = session.profile.as_ref().unwrap();
        assert_eq!(reopened.selected, Some(0));
        assert_eq!(reopened.timeline[0].step_bytes, Some(1024));
        assert_eq!(reopened.timeline[1].step_bytes, None);
        assert_eq!(session.review.as_ref().unwrap().scene, "小岛");
        session.close_review();
        let mut previous = session.profile.take().unwrap();
        assert_eq!(previous.selected, Some(1));
        let baseline = performance::Baseline {
            scene: "小岛".to_owned(),
            data: load(&path).unwrap().data,
        };
        previous.p95 = 38.;
        assert!(previous.compare_text("小岛", &baseline).contains("P95 -3.00 ms"));
        assert!(previous.compare_text("小镇", &baseline).contains("场景或配置不同"));
        previous.timeline[0].extra.commands = -1.;
        std::fs::write(&path, encode(&previous, "x").unwrap()).unwrap();
        assert!(load(&path).is_err());
        previous.timeline[0].extra.commands = 0.;
        previous.selected = Some(5);
        std::fs::write(&path, encode(&previous, "x").unwrap()).unwrap();
        assert!(load(&path).is_err());
        std::fs::remove_file(path).unwrap();
    }
}
