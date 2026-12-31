use super::*;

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
            self.loading = true;
            self.status = "正在从备份恢复到未保存的新场景…".into();
            self.viewport
                .post(json!({"op":"restoreBackup","name":entries[index].0}));
        }
    }
}

#[cfg(test)]
mod tests {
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
}
