use super::*;
use std::path::Path;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct RecoveryOffer {
    pub name: String,
    pub label: String,
}

pub fn newer_auto_backup(project_root: &Path, scene_path: &Path) -> Option<RecoveryOffer> {
    if project_root.as_os_str().is_empty() || scene_path.as_os_str().is_empty() {
        return None;
    }
    let scene_mtime = std::fs::metadata(scene_path).ok()?.modified().ok()?;
    let threshold = scene_mtime + Duration::from_secs(2);
    let folder = project_root.join("Library/Backups");
    let mut best: Option<(std::time::SystemTime, String, String)> = None;
    for entry in std::fs::read_dir(folder).into_iter().flatten().flatten() {
        let Ok(kind) = entry.file_type() else {
            continue;
        };
        if kind.is_symlink() || !kind.is_file() {
            continue;
        }
        let Ok(name) = entry.file_name().into_string() else {
            continue;
        };
        let Some(label) = backup_time(&name) else {
            continue;
        };
        let Ok(mtime) = entry.metadata().and_then(|m| m.modified()) else {
            continue;
        };
        if mtime <= threshold {
            continue;
        }
        if best
            .as_ref()
            .is_none_or(|(prev_t, prev_name, _)| (mtime, &name) > (*prev_t, prev_name))
        {
            best = Some((mtime, name, label));
        }
    }
    best.map(|(_, name, label)| RecoveryOffer { name, label })
}

fn backup_time(name: &str) -> Option<String> {
    let mut parts = name.strip_prefix("auto-")?.strip_suffix(".cgs")?.split('-');
    let date = parts.next()?;
    let time = parts.next()?;
    let ms = parts.next()?;
    let id = parts.next()?;
    if date.len() != 8
        || time.len() != 6
        || ms.len() != 3
        || id.len() != 32
        || parts.next().is_some()
        || !date
            .bytes()
            .chain(time.bytes())
            .chain(ms.bytes())
            .all(|x| x.is_ascii_digit())
        || !id.bytes().all(|x| x.is_ascii_hexdigit())
    {
        return None;
    }
    Some(format!(
        "{}-{}-{}   {}:{}:{}.{}  UTC",
        &date[..4],
        &date[4..6],
        &date[6..],
        &time[..2],
        &time[2..4],
        &time[4..],
        ms
    ))
}

impl Studio {
    pub fn try_close(&mut self, window: &Window, cx: &mut Context<Self>) -> bool {
        if !self.confirm_world_change(window) {return false;}
        if self.saving || self.session.busy {
            self.log("请等待当前操作完成。");
            cx.notify();
            return false;
        }
        if !self.doc.dirty() {
            return true;
        }
        if self.session.playing {
            self.log("请先停止游戏，再保存编辑中的场景。");
            cx.notify();
            return false;
        }
        // SAFETY: the window owns this synchronous modal and the strings are static.
        let choice = unsafe {
            MessageBoxW(
                viewport::native_id(window),
                windows_sys::w!("关闭前保存当前场景吗？\n选择“否”将放弃未保存的改动。"),
                windows_sys::w!("淬光 Studio"),
                MB_YESNOCANCEL | MB_ICONQUESTION,
            )
        };
        if choice == IDYES {
            if self.doc.path.as_os_str().is_empty() {
                self.prompt_save(false, true, cx);
            } else {
                self.close_after_save = true;
                self.save_copy(self.doc.path.clone(), true);
            }
            cx.notify();
        }
        choice == IDNO
    }

    pub fn schedule_backups(cx: &mut Context<Self>, seconds: u64) -> gpui::Task<()> {
        cx.spawn(async move |this, cx| {
            loop {
                cx.background_executor()
                    .timer(Duration::from_secs(seconds))
                    .await;
                if this
                    .update(cx, |s, _| {
                        if s.doc.project_explicit
                            && s.doc.dirty()
                            && !s.saving
                            && !s.loading
                            && !s.session.busy
                            && !s.session.playing
                            && s.scrub.is_none()
                            && s.session.gesture.is_none()
                        {
                            s.viewport.post(json!({"op":"backup","auto":true}));
                        }
                    })
                    .is_err()
                {
                    break;
                }
            }
        })
    }

    pub fn check_recovery_backup(&mut self) {
        if self.check.is_some() || self.benchmark.is_some() || !self.doc.project_explicit {
            self.recovery_prompt = None;
            return;
        }
        self.recovery_prompt = newer_auto_backup(&self.doc.project_root, &self.doc.path);
    }

    pub fn recover_latest_backup(&mut self, window: &Window) {
        let Some(offer) = self.recovery_prompt.clone() else {
            return;
        };
        if !self.doc.dirty() || confirm_discard(window) {
            self.recovery_prompt = None;
            self.status = "正在从最新自动备份恢复到未保存的新场景…".into();
            self.load_request(json!({"op":"restoreBackup","name":offer.name}));
        }
    }

    pub fn restore_backup(&mut self, window: &Window) {
        let folder = self.doc.project_root.join("Library/Backups");
        let mut entries: Vec<_> = std::fs::read_dir(folder)
            .into_iter()
            .flatten()
            .flatten()
            .filter_map(|entry| {
                if !entry.file_type().ok()?.is_file() {
                    return None;
                }
                let name = entry.file_name().into_string().ok()?;
                let label = backup_time(&name)?;
                Some((name, label))
            })
            .collect();
        entries.sort_unstable_by(|a, b| b.0.cmp(&a.0));
        if entries.is_empty() {
            self.log("此项目还没有可用的场景备份。");
            return;
        }
        if let Some(index) = commands::choose(entries.iter().take(10).map(|e| e.1.as_str()), window)
            && (!self.doc.dirty() || confirm_discard(window))
        {
            self.recovery_prompt = None;
            self.status = "正在从备份恢复到未保存的新场景…".into();
            self.load_request(json!({"op":"restoreBackup","name":entries[index].0}));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn backup_labels_are_validated() {
        assert_eq!(
            super::backup_time("auto-20261231-085345-123-123456789abcdef0123456789abcdef0.cgs")
                .as_deref(),
            Some("2026-12-31   08:53:45.123  UTC")
        );
        assert!(super::backup_time("auto-20261231-../../secret.cgs").is_none());
        assert!(
            super::backup_time("auto-乱码00-085345-123-123456789abcdef0123456789abcdef0.cgs")
                .is_none()
        );
    }

    #[test]
    fn newer_auto_backup_detects_newer_valid_backups_only() {
        let root = std::env::temp_dir().join(format!(
            "cuiguang-recovery-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap_or_default()
                .as_nanos()
        ));
        let backups = root.join("Library/Backups");
        let scenes = root.join("Assets/Scenes");
        std::fs::create_dir_all(&backups).unwrap();
        std::fs::create_dir_all(&scenes).unwrap();
        let scene = scenes.join("Main.cgs");
        std::fs::write(&scene, b"scene").unwrap();
        // Empty scene path never triggers recovery prompt
        assert!(newer_auto_backup(&root, Path::new("")).is_none());
        // Malformed backup name is ignored
        let bad = backups.join("not-a-backup.cgs");
        std::fs::write(&bad, b"bad").unwrap();
        assert!(newer_auto_backup(&root, &scene).is_none());
        // Same-second backup does not trigger false positive
        let same_time = backups.join("auto-20261231-085345-123-123456789abcdef0123456789abcdef0.cgs");
        std::fs::write(&same_time, b"backup").unwrap();
        assert!(newer_auto_backup(&root, &scene).is_none());
        // Explicitly age the scene file by 10 seconds -> backup is newer
        let old = std::time::SystemTime::now() - Duration::from_secs(10);
        let file = std::fs::OpenOptions::new().write(true).open(&scene).unwrap();
        file.set_modified(old).unwrap();
        drop(file);
        let offer = newer_auto_backup(&root, &scene).expect("expected newer backup offer");
        assert_eq!(
            offer.name,
            "auto-20261231-085345-123-123456789abcdef0123456789abcdef0.cgs"
        );
        let _ = std::fs::remove_dir_all(&root);
    }
}
