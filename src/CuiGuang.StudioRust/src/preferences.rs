use super::*;

// EditorPreferences in the bridge owns persistence and validation.
#[derive(Clone, Copy, serde::Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub(crate) struct Preferences {
    auto_backup: bool,
    backup_seconds: u64,
    pub clear_on_play: bool,
    pub grid: bool,
    snap: bool,
    move_step: f32,
    rotate_step: f32,
    scale_step: f32,
    look_sensitivity: f32,
    invert_y: bool,
}

impl Default for Preferences {
    fn default() -> Self {
        Self {
            auto_backup: true,
            backup_seconds: 90,
            clear_on_play: false,
            grid: false,
            snap: false,
            move_step: 0.5,
            rotate_step: 15.,
            scale_step: 0.1,
            look_sensitivity: 1.,
            invert_y: false,
        }
    }
}

impl Preferences {
    pub fn steps(self, enabled: bool) -> [f32; 3] {
        if enabled {
            [self.move_step, self.rotate_step, self.scale_step]
        } else {
            [0.; 3]
        }
    }

    pub fn look_scale(self) -> (f32, f32) {
        let scale = 0.004 * self.look_sensitivity;
        (scale, if self.invert_y { -scale } else { scale })
    }
}

impl Studio {
    pub(crate) fn snap_steps(&self, ctrl: bool) -> [f32; 3] {
        if self.session.snap || ctrl {
            self.session
                .snap_steps
                .unwrap_or_else(|| self.preferences.steps(true))
        } else {
            [0.; 3]
        }
    }

    pub(crate) fn snap_menu(&self) -> Vec<native_menu::Item> {
        use native_menu::Item;
        let current = self.snap_steps(true);
        let mut entries = vec![
            if self.session.snap {
                Item::Checked("启用增量吸附".into(), Action::Snap)
            } else {
                Item::Command("启用增量吸附".into(), Action::Snap)
            },
            Item::Separator,
        ];
        for (i, (name, values)) in [
            ("移动", [0.01, 0.05, 0.1, 0.25, 0.5, 1., 2., 5., 10.]),
            ("旋转", [1., 5., 10., 15., 22.5, 30., 45., 60., 90.]),
            ("缩放", [0.01, 0.025, 0.05, 0.1, 0.125, 0.2, 0.25, 0.5, 1.]),
        ]
        .into_iter()
        .enumerate()
        {
            let suffix = if i == 1 { "°" } else { "" };
            let mut choices = vec![
                Item::Disabled(format!("当前 {}{suffix}", current[i])),
                Item::Separator,
            ];
            for v in values {
                let mut steps = current;
                steps[i] = v;
                let action = Action::SetSnapSteps(Some(steps));
                let label = format!("{v}{suffix}");
                choices.push(if current[i] == v {
                    Item::Checked(label, action)
                } else {
                    Item::Command(label, action)
                });
            }
            entries.push(Item::Group(name, choices));
        }
        entries.extend([
            Item::Separator,
            Item::Command("恢复首选项步长".into(), Action::SetSnapSteps(None)),
        ]);
        entries
    }

    pub fn apply_preferences(&mut self, data: Value, cx: &mut Context<Self>) {
        if self.check.is_some() || self.benchmark.is_some() {
            return;
        }
        let next: Preferences = serde_json::from_value(data).unwrap_or(self.preferences);
        // Preserve temporary toolbar overrides on scene changes and dialog cancel.
        if next.grid != self.preferences.grid {
            if let Some((_, grid)) = &mut self.session.before_2d {
                *grid = next.grid;
            }
            self.set_grid(next.grid);
        }
        if next.snap != self.preferences.snap {
            self.session.snap = next.snap;
        }
        if next.steps(true) != self.preferences.steps(true) {
            self.session.snap_steps = None;
        }
        if next.auto_backup != self.backup_timer.is_some()
            || next.backup_seconds != self.preferences.backup_seconds
        {
            // Replacing the owned task cancels the previous timer immediately.
            self.backup_timer = next
                .auto_backup
                .then(|| Self::schedule_backups(cx, next.backup_seconds));
        }
        self.preferences = next;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn editor_preferences_drive_navigation_and_snapping() {
        let settings: Preferences = serde_json::from_value(json!({
            "autoBackup": false, "backupSeconds": 600, "clearOnPlay": true,
            "grid": true, "snap": true, "moveStep": 0.25, "rotateStep": 30.,
            "scaleStep": 0.5, "lookSensitivity": 2., "invertY": true
        }))
        .unwrap();
        assert!(!settings.auto_backup && settings.clear_on_play && settings.grid && settings.snap);
        assert_eq!(settings.backup_seconds, 600);
        assert_eq!(settings.steps(false), [0.; 3]);
        assert_eq!(settings.steps(true), [0.25, 30., 0.5]);
        assert_eq!(settings.look_scale(), (0.008, -0.008));
        assert_eq!(Preferences::default().look_scale(), (0.004, 0.004));
    }
}
