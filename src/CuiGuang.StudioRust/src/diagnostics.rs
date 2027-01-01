//! Release builds have no console. Keep rendering failures on disk even if
//! the native window callback aborts before our editor can display a message.
use std::{fs, io::Write, path::Path};

struct GraphicsLog;

impl log::Log for GraphicsLog {
    fn enabled(&self, meta: &log::Metadata) -> bool {
        meta.level() == log::Level::Error && meta.target().starts_with("gpui")
    }

    fn log(&self, record: &log::Record) {
        if self.enabled(record.metadata()) {
            report(format_args!("{} {}", record.target(), record.args()));
        }
    }

    fn flush(&self) {}
}

pub fn install() {
    let previous = std::panic::take_hook();
    std::panic::set_hook(Box::new(move |info| {
        report(format_args!("panic {info}"));
        previous(info);
    }));
    if log::set_logger(&GraphicsLog).is_ok() {
        log::set_max_level(log::LevelFilter::Error);
    }
}

pub fn report(message: impl std::fmt::Display) {
    if let Some(root) = std::env::var_os("LOCALAPPDATA") {
        let dir = Path::new(&root).join("CuiGuang/Studio");
        let _ = append(&dir, &message);
    }
}

fn append(dir: &Path, message: &dyn std::fmt::Display) -> std::io::Result<()> {
    fs::create_dir_all(dir)?;
    let path = dir.join("studio.log");
    if fs::metadata(&path).is_ok_and(|meta| meta.len() >= 1024 * 1024) {
        fs::rename(&path, dir.join("studio.previous.log"))?;
    }
    let mut file = fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(path)?;
    let time = time::OffsetDateTime::now_utc();
    let pid = std::process::id();
    file.write_all(format!("{time} [{pid}] {message}\n").as_bytes())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn preserves_the_previous_log_across_rotation() {
        let dir = std::env::temp_dir().join(format!("cg-log-{}", std::process::id()));
        fs::create_dir(&dir).unwrap();
        let path = dir.join("studio.log");
        append(&dir, &"first failure").unwrap();
        fs::OpenOptions::new()
            .write(true)
            .open(&path)
            .unwrap()
            .set_len(1024 * 1024)
            .unwrap();
        append(&dir, &"second failure").unwrap();
        assert!(
            fs::read_to_string(dir.join("studio.previous.log"))
                .unwrap()
                .contains("first failure")
        );
        assert!(fs::read_to_string(path).unwrap().contains("second failure"));
        fs::remove_dir_all(dir).unwrap();
    }
}
