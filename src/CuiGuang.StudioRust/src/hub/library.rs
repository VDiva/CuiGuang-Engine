use serde::{Deserialize, Serialize};
use std::{
    cmp::Reverse,
    collections::HashMap,
    env,
    fs::{self, File},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    time::{SystemTime, UNIX_EPOCH},
};

#[derive(Clone, Debug, Serialize, Deserialize)]
pub(super) struct Entry {
    pub name: String,
    pub path: PathBuf,
    pub kind: String,
    #[serde(skip)]
    pub missing: bool,
    #[serde(default)]
    pub pinned: bool,
    #[serde(default)]
    pub time: u64,
}

pub(super) struct Library {
    pub entries: Vec<Entry>,
    file: PathBuf,
}

fn home_override() -> Option<PathBuf> {
    env::var_os("CUIGUANG_HUB_HOME")
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
}

fn profile() -> PathBuf {
    env::var_os("USERPROFILE")
        .map(PathBuf::from)
        .unwrap_or_else(env::temp_dir)
}

pub(super) fn default_folder() -> PathBuf {
    home_override()
        .map(|p| p.join("Projects"))
        .unwrap_or_else(|| profile().join("Documents/CuiGuangProjects"))
}

fn seconds(time: SystemTime) -> u64 {
    time.duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}

pub(super) fn time_label(time: u64) -> String {
    if time == 0 {
        return "时间未知".into();
    }
    let elapsed = seconds(SystemTime::now()).saturating_sub(time);
    match elapsed {
        0..60 => "刚刚".into(),
        60..3600 => format!("{} 分钟前", elapsed / 60),
        3600..86400 => format!("{} 小时前", elapsed / 3600),
        86400..2592000 => format!("{} 天前", elapsed / 86400),
        2592000..31536000 => format!("{} 个月前", elapsed / 2592000),
        _ => format!("{} 年前", elapsed / 31536000),
    }
}

fn is_manifest(path: &Path) -> bool {
    path.extension()
        .is_some_and(|s| s.eq_ignore_ascii_case("cgproject"))
}

fn key(path: &Path) -> String {
    // Windows dialogs may return a verbatim path for the same file.
    let absolute = if path.is_relative() {
        std::path::absolute(path).ok()
    } else {
        None
    };
    let value = absolute
        .as_deref()
        .unwrap_or(path)
        .to_string_lossy()
        .replace('/', "\\")
        .to_lowercase();
    if let Some(unc) = value.strip_prefix(r"\\?\unc\") {
        return format!(r"\\{unc}");
    }
    value.strip_prefix(r"\\?\").unwrap_or(&value).to_owned()
}

fn modified(path: &Path) -> u64 {
    fs::metadata(path)
        .and_then(|meta| meta.modified())
        .map(seconds)
        .unwrap_or(0)
}

// File.ReadAllText in ProjectDatabase also accepts the UTF-16 BOM used by Windows PowerShell.
fn manifest_json(bytes: &[u8]) -> Result<serde_json::Value, String> {
    let utf16 = bytes.starts_with(b"\xff\xfe") || bytes.starts_with(b"\xfe\xff");
    let parsed = if utf16 {
        let be = bytes[0] == 0xfe;
        let pairs = bytes[2..].chunks_exact(2);
        if !pairs.remainder().is_empty() {
            return Err("项目文件的 UTF-16 编码不完整。".into());
        }
        let words = pairs
            .map(|p| {
                if be {
                    u16::from_be_bytes([p[0], p[1]])
                } else {
                    u16::from_le_bytes([p[0], p[1]])
                }
            })
            .collect::<Vec<_>>();
        let text = String::from_utf16(&words).map_err(|_| "项目文件的 UTF-16 编码无效。")?;
        serde_json::from_str(&text)
    } else {
        serde_json::from_slice(bytes.strip_prefix(b"\xef\xbb\xbf").unwrap_or(bytes))
    };
    parsed.map_err(|_| "项目描述文件不是有效的 JSON。".into())
}

// Read the manifest only. ProjectDatabase.Open would index Assets and create sidecars.
fn read_entry(path: &Path) -> Result<Entry, String> {
    if !is_manifest(path) || !path.is_file() {
        return Err("找不到 .cgproject 项目文件。".into());
    }
    let mut bytes = Vec::new();
    File::open(path)
        .and_then(|f| f.take(1_048_577).read_to_end(&mut bytes))
        .map_err(|e| format!("无法读取项目文件，{e}"))?;
    if bytes.len() > 1_048_576 {
        return Err("项目描述文件超过 1 MB。".into());
    }
    let json = manifest_json(&bytes)?;
    let field = |name: &str| {
        json.as_object()?
            .iter()
            .find(|(k, _)| k.eq_ignore_ascii_case(name))
            .map(|(_, v)| v)
    };
    if field("Version").and_then(|v| v.as_u64()) != Some(1) {
        return Err("暂不支持此项目版本。".into());
    }
    let name = field("Name")
        .and_then(|v| v.as_str())
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .ok_or("项目描述文件缺少项目名称。")?;
    let two_d = field("Template")
        .and_then(|v| v.as_str())
        .is_some_and(|t| t.eq_ignore_ascii_case("2d"));
    let last = path
        .parent()
        .map(|root| modified(&root.join("Library/LastScene.json")))
        .unwrap_or(0);
    Ok(Entry {
        missing: false,
        name: name.to_owned(),
        path: path.to_owned(),
        kind: if two_d { "2D" } else { "3D" }.into(),
        pinned: false,
        time: modified(path).max(last).min(seconds(SystemTime::now())),
    })
}

fn resolve(path: &Path) -> Result<Entry, String> {
    let mut path = std::path::absolute(path).map_err(|e| format!("项目路径无效，{e}"))?;
    if path.is_dir() {
        let mut files = fs::read_dir(&path)
            .map_err(|e| format!("无法读取项目目录，{e}"))?
            .flatten()
            .map(|f| f.path())
            .filter(|p| is_manifest(p) && p.is_file());
        path = files.next().ok_or("所选目录没有 .cgproject 项目文件。")?;
        if files.next().is_some() {
            return Err("目录中有多个项目，请直接选择 .cgproject 文件。".into());
        }
    }
    read_entry(&path)
}

pub(crate) fn project_file(path: &Path) -> Result<PathBuf, String> {
    let file = resolve(path)?.path;
    // StudioDocument.Open rejects missing Assets. Report it before the Hub is closed.
    if !file
        .parent()
        .is_some_and(|root| root.join("Assets").is_dir())
    {
        return Err("项目缺少 Assets 文件夹，请检查项目是否完整。".into());
    }
    Ok(file)
}

fn sample_entries(root: &Path) -> Vec<Entry> {
    // Both Samples/Example.cgproject and Samples/Example/Example.cgproject are valid.
    // Inspect just one level of known example folders.
    fs::read_dir(root)
        .into_iter()
        .flatten()
        .flatten()
        .filter_map(|item| {
            let kind = item.file_type().ok()?;
            let path = item.path();
            if kind.is_dir() || kind.is_file() && is_manifest(&path) {
                resolve(&path).ok()
            } else {
                None
            }
        })
        .collect()
}

fn samples() -> Vec<Entry> {
    let Ok(exe) = env::current_exe() else {
        return vec![];
    };
    let Some(dir) = exe.parent() else {
        return vec![];
    };
    let mut found = sample_entries(&dir.join("Samples"));
    found.extend(sample_entries(&dir.join("classic/Samples")));
    let crate_dir = Path::new(env!("CARGO_MANIFEST_DIR"));
    if dir.starts_with(crate_dir.join("target"))
        && let Some(root) = crate_dir.ancestors().nth(2)
    {
        found.extend(sample_entries(&root.join("Samples")));
    }
    found
}

fn read_list(path: &Path) -> io::Result<Option<Vec<Entry>>> {
    match fs::read(path) {
        Ok(bytes) => serde_json::from_slice(&bytes)
            .map(Some)
            .map_err(io::Error::other),
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e),
    }
}

fn sort(entries: &mut [Entry]) {
    entries.sort_by_key(|e| (Reverse(e.pinned), Reverse(e.time)));
}

impl Library {
    pub(super) fn load() -> Self {
        if let Some(home) = home_override() {
            return Self::from_home(home, Vec::new);
        }
        let data = env::var_os("LOCALAPPDATA")
            .map(PathBuf::from)
            .unwrap_or_else(|| profile().join("AppData/Local"));
        Self::from_home(data.join("CuiGuang/Hub"), samples)
    }

    fn from_home(home: PathBuf, initial: impl FnOnce() -> Vec<Entry>) -> Self {
        let file = home.join("projects.json");
        let mut entries = match read_list(&file) {
            Ok(Some(records)) => Self::refresh(records),
            Ok(None) => Self::unique(initial()),
            Err(_) => Vec::new(),
        };
        sort(&mut entries);
        Self { entries, file }
    }

    fn refresh(source: Vec<Entry>) -> Vec<Entry> {
        let mut entries = Self::unique(source);
        // A disconnected drive must not erase a project or its last known name.
        for entry in &mut entries {
            if let Ok(fresh) = read_entry(&entry.path) {
                entry.name = fresh.name;
                entry.kind = fresh.kind;
                entry.missing = false;
                entry.time = entry.time.max(fresh.time);
            } else {
                entry.missing = !entry.path.is_file();
            }
        }
        entries
    }

    fn unique(source: Vec<Entry>) -> Vec<Entry> {
        let mut entries: Vec<Entry> = vec![];
        let mut indices = HashMap::<String, usize>::new();
        for entry in source {
            if !entry.path.is_absolute() || !is_manifest(&entry.path) {
                continue;
            }
            let id = key(&entry.path);
            if let Some(&i) = indices.get(&id) {
                entries[i].pinned |= entry.pinned;
                entries[i].time = entries[i].time.max(entry.time);
                continue;
            }
            indices.insert(id, entries.len());
            entries.push(entry);
        }
        entries
    }

    pub(super) fn remember(&mut self, path: &Path) -> Result<(), String> {
        let mut item = resolve(path)?;
        item.time = seconds(SystemTime::now());
        self.update(move |entries| {
            let id = key(&item.path);
            if let Some(pos) = entries.iter().position(|e| key(&e.path) == id) {
                item.pinned = entries.remove(pos).pinned;
            }
            entries.insert(0, item);
            Ok(())
        })
    }

    pub(super) fn pin(&mut self, path: &Path) -> Result<(), String> {
        let id = key(path);
        // Pin is an intent based on the row the user saw, even when another Hub
        // has already made the same change between this window's load and click.
        let pinned = !self
            .entries
            .iter()
            .find(|e| key(&e.path) == id)
            .ok_or("项目记录已移除。")?
            .pinned;
        self.update(|entries| {
            let entry = entries
                .iter_mut()
                .find(|e| key(&e.path) == id)
                .ok_or("项目记录已移除。")?;
            entry.pinned = pinned;
            Ok(())
        })
    }

    pub(super) fn forget(&mut self, path: &Path) -> Result<(), String> {
        self.update(|entries| {
            let id = key(path);
            entries.retain(|entry| key(&entry.path) != id);
            Ok(())
        })
    }

    fn update(
        &mut self,
        edit: impl FnOnce(&mut Vec<Entry>) -> Result<(), String>,
    ) -> Result<(), String> {
        let dir = self.file.parent().unwrap();
        let failure = |e: io::Error| format!("无法更新项目列表，{e}");
        fs::create_dir_all(dir).map_err(failure)?;
        let guard = File::options()
            .create(true)
            .truncate(false)
            .read(true)
            .write(true)
            .open(dir.join("projects.lock"))
            .map_err(failure)?;
        // Wait briefly for another local writer. Never hold the lock while
        // accessing potentially disconnected project drives.
        for attempt in 0..=10 {
            if guard.try_lock().is_ok() {
                break;
            }
            if attempt == 10 {
                return Err("另一个启动器正在更新项目列表，请稍后重试。".into());
            }
            std::thread::sleep(std::time::Duration::from_millis(5));
        }
        // Merge changes from other Hub instances before committing this edit.
        let mut next = read_list(&self.file)
            .map_err(failure)?
            .map(Self::unique)
            .unwrap_or_else(|| self.entries.clone());
        if let Err(error) = edit(&mut next) {
            drop(guard);
            self.entries = Self::refresh(next);
            sort(&mut self.entries);
            return Err(error);
        }
        // Persist recency order, including same-second ties. Pinning changes
        // the presentation only, so unpinning restores the exact prior order.
        let bytes = serde_json::to_vec_pretty(&next).map_err(|e| e.to_string())?;
        let tmp = dir.join(format!(
            "projects-{}-{}.tmp",
            std::process::id(),
            SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap_or_default()
                .as_nanos()
        ));
        let mut out = File::create_new(&tmp).map_err(failure)?;
        let result = out.write_all(&bytes).and_then(|_| out.sync_all());
        drop(out);
        if let Err(e) = result.and_then(|_| fs::rename(&tmp, &self.file)) {
            let _ = fs::remove_file(tmp);
            return Err(failure(e));
        }
        drop(guard);
        self.entries = Self::refresh(next);
        sort(&mut self.entries);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Scratch(PathBuf);
    impl Scratch {
        fn new() -> Self {
            let path = env::temp_dir().join(format!(
                "cuiguang-hub-{}-{}",
                std::process::id(),
                SystemTime::now()
                    .duration_since(UNIX_EPOCH)
                    .unwrap()
                    .as_nanos()
            ));
            fs::create_dir(&path).unwrap();
            Self(path)
        }
        fn project(&self, name: &str) -> PathBuf {
            let folder = self.0.join(name);
            fs::create_dir(&folder).unwrap();
            let path = folder.join(format!("{name}.cgproject"));
            fs::write(
                &path,
                serde_json::json!({"Version":1,"Name":name}).to_string(),
            )
            .unwrap();
            path
        }
        fn load(&self) -> Library {
            Library::from_home(self.0.join("本地记录"), Vec::new)
        }
    }
    impl Drop for Scratch {
        fn drop(&mut self) {
            if let (Ok(target), Ok(parent)) =
                (self.0.canonicalize(), env::temp_dir().canonicalize())
                && target.parent() == Some(parent.as_path())
                && target.file_name() == self.0.file_name()
            {
                let _ = fs::remove_dir_all(target);
            }
        }
    }

    #[test]
    fn manifest_or_directory_bom_and_validation() {
        let temp = Scratch::new();
        let path = temp.project("云海 01");
        let root = path.parent().unwrap();
        fs::write(
            &path,
            "\u{feff}{\"version\":1,\"name\":\"云海\",\"Template\":\"2d\"}",
        )
        .unwrap();
        assert!(project_file(root).unwrap_err().contains("Assets"));
        assert_eq!(resolve(&path).unwrap().kind, "2D");
        assert!(!root.join("Assets").exists());
        assert!(!root.join("Library").exists());
        fs::create_dir(root.join("Assets")).unwrap();
        assert_eq!(project_file(root).unwrap(), path);
        fs::write(root.join("other.CGPROJECT"), "{}").unwrap();
        assert!(project_file(root).is_err());
        assert!(project_file(&path).is_ok());
        fs::write(&path, r#"{"Version":3,"Name":"不支持"}"#).unwrap();
        assert!(project_file(&path).is_err());
        assert!(project_file(&root.join("other.CGPROJECT")).is_err());
    }

    #[test]
    fn legacy_manifest_and_both_sample_layouts() {
        let temp = Scratch::new();
        let folder = temp.0.join("Samples");
        fs::create_dir(&folder).unwrap();
        let file = folder.join("示例.cgproject");
        let text = r#"{"Version":1,"Name":"旧工程 🪷"}"#;
        let raw = std::iter::once(0xfeffu16)
            .chain(text.encode_utf16())
            .flat_map(u16::to_le_bytes)
            .collect::<Vec<_>>();
        fs::write(&file, raw).unwrap();
        let single = sample_entries(&folder);
        assert_eq!(single.len(), 1);
        assert_eq!(single[0].name, "旧工程 🪷");
        assert_eq!(single[0].kind, "3D");
        let nested = folder.join("WorkflowLab");
        fs::create_dir(&nested).unwrap();
        fs::write(nested.join("WorkflowLab.cgproject"), text).unwrap();
        let unrelated = folder.join("Unrelated/Deep");
        fs::create_dir_all(&unrelated).unwrap();
        fs::write(unrelated.join("Excluded.cgproject"), text).unwrap();
        let all = sample_entries(&folder);
        assert_eq!(all.len(), 2);
        assert!(all.iter().any(|e| e.path.starts_with(&nested)));
        assert!(manifest_json(&[0xff, 0xfe, 32]).is_err());
    }

    #[test]
    fn stale_windows_pin_by_intent_and_do_not_resurrect_removed_records() {
        let temp = Scratch::new();
        let one = temp.project("一");
        let two = temp.project("二");
        let mut a = temp.load();
        a.remember(&one).unwrap();
        a.remember(&two).unwrap();
        let mut b = temp.load();
        a.pin(&one).unwrap();
        b.pin(&one).unwrap();
        assert!(temp.load().entries[0].pinned);
        a.pin(&one).unwrap();
        b.pin(&one).unwrap();
        let recent = temp.load();
        assert_eq!(recent.entries[0].path, two);
        assert!(!recent.entries[1].pinned);
        a.forget(&one).unwrap();
        assert!(b.pin(&one).is_err());
        assert_eq!(b.entries.len(), 1);
        assert_eq!(temp.load().entries.len(), 1);
    }

    #[test]
    fn pin_deduplicate_preserve_missing_and_remove_only_record() {
        let temp = Scratch::new();
        let one = temp.project("第一章");
        let two = temp.project("第二章");
        let mut hub = temp.load();
        hub.remember(&one).unwrap();
        hub.pin(&one).unwrap();
        hub.remember(one.parent().unwrap()).unwrap();
        hub.remember(&two).unwrap();
        let mut reopened = temp.load();
        assert_eq!(reopened.entries.len(), 2);
        assert_eq!(reopened.entries[0].path, one);
        assert!(reopened.entries[0].pinned);
        assert_eq!(reopened.entries[0].kind, "3D");
        reopened.forget(&two).unwrap();
        assert!(two.exists());
        fs::remove_file(&one).unwrap();
        let mut stale = temp.load();
        assert_eq!(stale.entries[0].name, "第一章");
        stale.pin(&one).unwrap();
        assert!(!stale.entries[0].pinned);
        stale.forget(&one).unwrap();
        assert!(temp.load().entries.is_empty());
        assert_eq!(
            key(Path::new(r"\\?\C:\游戏\Demo.cgproject")),
            key(Path::new("c:/游戏/demo.CGPROJECT"))
        );
    }

    #[test]
    fn separate_instances_merge_and_bad_record_is_not_overwritten() {
        let temp = Scratch::new();
        let first = temp.project("A");
        let second = temp.project("B");
        let mut a = temp.load();
        let mut b = temp.load();
        a.remember(&first).unwrap();
        b.remember(&second).unwrap();
        assert_eq!(temp.load().entries.len(), 2);
        a.pin(&first).unwrap();
        b.forget(&second).unwrap();
        assert!(temp.load().entries[0].pinned);
        fs::write(&a.file, "broken").unwrap();
        assert!(a.remember(&second).is_err());
        assert_eq!(fs::read_to_string(a.file).unwrap(), "broken");
    }

    #[test]
    fn sample_is_discovered_once_and_renamed_manifest_stays_current() {
        let temp = Scratch::new();
        let file = temp.project("Example");
        let mut library = Library::from_home(temp.0.join("本地记录"), || {
            vec![resolve(&file).unwrap()]
        });
        library.pin(&file).unwrap();
        fs::write(&file, r#"{"Version":1,"Name":"示例","Template":"2D"}"#).unwrap();
        let mut reloaded = temp.load();
        reloaded.pin(&file).unwrap();
        assert_eq!(reloaded.entries[0].name, "示例");
        assert_eq!(reloaded.entries[0].kind, "2D");
        reloaded.forget(&file).unwrap();
        assert!(
            Library::from_home(temp.0.join("本地记录"), || panic!(
                "sample rediscovered"
            ))
            .entries
            .is_empty()
        );
    }

    #[test]
    fn relative_time_uses_seconds() {
        let now = seconds(SystemTime::now());
        assert_eq!(time_label(now + 1), "刚刚");
        assert_eq!(time_label(now - 190), "3 分钟前");
        assert_eq!(time_label(now - 7300), "2 小时前");
        assert_eq!(time_label(now - 86401), "1 天前");
        assert_eq!(time_label(0), "时间未知");
    }
}
