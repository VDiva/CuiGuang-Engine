use super::*;
use std::{fs, path::Path};

// Mirrors AssetCatalog.assetKinds. C# files retain their dedicated template and
// attach actions. The .prefab template creates an empty asset without a selection.
pub const RESOURCES: &[(&str, &str, &str)] = &[
    (".cgs", "场景", "基础"),
    (".prefab", "预制体", "基础"),
    (".cgbp", "事件蓝图", "基础"),
    (".cgmat", "材质", "基础"),
    (".cgmi", "材质实例", "基础"),
    (".cgclip", "动画序列", "动画与演出"),
    (".cgstate", "动画状态机", "动画与演出"),
    (".cganim", "角色动画", "动画与演出"),
    (".cgtimeline", "时间轴", "动画与演出"),
    (".cgui", "UI 界面", "界面与特效"),
    (".cg2d", "2D 工程", "界面与特效"),
    (".cgfx", "粒子特效", "界面与特效"),
    (".cgworld", "地形与植被", "世界与关卡"),
    (".cgphys", "物理场景", "世界与关卡"),
    (".cgnav", "导航网格", "世界与关卡"),
    (".cgplay", "关卡集", "世界与关卡"),
    (".cgbt", "AI 行为树", "AI 与玩法"),
    (".cgbb", "AI 黑板", "AI 与玩法"),
    (".cgdialogue", "对话树", "AI 与玩法"),
    (".cgquest", "任务配置", "AI 与玩法"),
    (".cgskill", "技能配置", "AI 与玩法"),
    (".cgtable", "数据表", "AI 与玩法"),
    (".csv", "CSV 表格", "表格"),
    (".xlsx", "Excel 工作簿", "表格"),
    (".cginput", "输入映射", "项目设置"),
    (".cgaudio", "音频混音", "项目设置"),
    (".cgdisplay", "画面与辅助", "项目设置"),
];

pub fn resource_extension(path: &Path) -> Option<&'static str> {
    let suffix = path.extension()?.to_str()?;
    RESOURCES
        .iter()
        .find(|item| item.0[1..].eq_ignore_ascii_case(suffix))
        .map(|item| item.0)
}

fn resource_label(extension: &str) -> Option<&'static str> {
    RESOURCES
        .iter()
        .find(|item| item.0 == extension)
        .map(|item| item.1)
}

fn resource_icon(extension: &str) -> &'static str {
    match extension {
        ".cgs" | ".cgworld" | ".cgplay" | ".cgbt" | ".cgstate" => "layers",
        ".prefab" | ".cgphys" => "wire",
        ".cgmat" | ".cgmi" => "sphere",
        ".cgclip" => "play",
        ".cgtimeline" => "history",
        ".cginput" | ".cgskill" | ".cganim" => "game",
        ".cgui" | ".cg2d" => "focus",
        ".cgfx" => "light",
        ".cgtable" | ".csv" | ".xlsx" | ".cgnav" => "grid",
        ".cgquest" => "check",
        ".cgaudio" => "audio",
        ".cgbb" | ".cgdisplay" => "props",
        ".cgdialogue" => "console",
        ".cgbp" => "profile",
        _ => "file",
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum NewAsset {
    Folder,
    Script,
    ScriptAttach,
    Config,
    Bindings,
    Prefab,
    Resource(&'static str),
}

impl NewAsset {
    pub fn title(self) -> &'static str {
        match self {
            Self::Folder => "新建文件夹",
            Self::Script => "新建 C# 脚本",
            Self::ScriptAttach => "新建并挂载脚本",
            Self::Bindings => "UI 绑定脚本",
            Self::Config => "配置",
            Self::Prefab => "保存预制体",
            Self::Resource(".prefab") => "空白预制体",
            Self::Resource(ext) => resource_label(ext).unwrap_or("资源"),
        }
    }

    fn command(self) -> &'static str {
        match self {
            Self::Folder => "folder",
            Self::Script => "script",
            Self::ScriptAttach => "scriptAttach",
            Self::Bindings => "uiBindings",
            Self::Config => "config",
            Self::Prefab => "prefab",
            Self::Resource(_) => "resource",
        }
    }

    pub fn extension(self) -> &'static str {
        match self {
            Self::Folder => "",
            Self::Script | Self::ScriptAttach | Self::Bindings => ".cs",
            Self::Config => ".asset",
            Self::Prefab => ".prefab",
            Self::Resource(ext) => ext,
        }
    }

    fn suggest(self, object: &str) -> String {
        match self {
            Self::Folder => "新建文件夹".into(),
            Self::Script | Self::ScriptAttach => "SpinController".into(),
            Self::Config => "NewConfig".into(),
            Self::Resource(ext) => format!("新建{}", resource_label(ext).unwrap_or("资源")),
            Self::Bindings => format!(
                "UI{}Bindings",
                object
                    .chars()
                    .filter(|c| c.is_alphanumeric())
                    .take(36)
                    .collect::<String>()
            ),
            Self::Prefab => {
                let stem = object
                    .trim()
                    .trim_matches('.')
                    .replace(['<', '>', ':', '"', '/', '\\', '|', '?', '*'], "_");
                if stem.is_empty() {
                    "Prefab".into()
                } else {
                    stem
                }
            }
        }
    }

    fn validate(self, value: &str) -> Result<&str, &'static str> {
        let extension = self.extension();
        if matches!(self, Self::Resource(_)) && resource_label(extension).is_none() {
            return Err("不支持该资源类型。");
        }
        let stem = if !extension.is_empty() && value.to_ascii_lowercase().ends_with(extension) {
            &value[..value.len() - extension.len()]
        } else {
            value
        };
        if stem.trim() != stem
            || stem.is_empty()
            || stem.starts_with('.')
            || stem.ends_with('.')
            || stem.contains(['<', '>', ':', '"', '/', '\\', '|', '?', '*'])
            || stem.chars().any(char::is_control)
            || stem.encode_utf16().count() + extension.len() > 160
        {
            return Err("请输入有效名称，不能包含路径、首尾空格或特殊符号。");
        }
        if matches!(self, Self::Script | Self::ScriptAttach | Self::Bindings)
            && (stem.starts_with(|c: char| c.is_ascii_digit())
                || stem
                    .chars()
                    .any(|c| c.is_ascii() && c != '_' && !c.is_ascii_alphanumeric()))
        {
            return Err("请输入有效的 C# 类名，例如 SpinController。");
        }
        Ok(stem)
    }
}

#[derive(serde::Deserialize)]
pub struct Config {
    pub title: String,
    pub file: String,
    #[serde(rename = "type")]
    pub class: String,
}

#[derive(Default)]
pub struct Browser {
    pub configs: Vec<Config>,
    pub config: usize,
    pub root: PathBuf,
    pub folder: PathBuf,
    pub filter: String,
    pub embedded: bool,
    pub files: Vec<Entry>,
    pub folders: Vec<PathBuf>,
    pub scroll: UniformListScrollHandle,
    pub reveal: std::cell::Cell<Option<usize>>,
    pub pending: Option<(NewAsset, String)>,
    pub parent_material: Option<PathBuf>,
    form_parent: Option<PathBuf>,
}

#[derive(Clone)]
pub struct Entry {
    pub path: PathBuf,
    pub icon: &'static str,
    pub title: String,
    pub openable: bool,
    pub media: bool,
}

// Keep in sync with Shared/MediaPreview.cs. The .cgaudio mixer is an editor
// document even though it shares the speaker icon with audio clips.
fn media_icon(extension: &str) -> Option<&'static str> {
    match extension {
        "wav" | "mp3" | "m4a" | "wma" | "ogg" | "aac" | "flac" | "opus" => Some("audio"),
        "mp4" | "m4v" | "wmv" | "avi" | "mov" | "mkv" | "webm" | "mpg" | "mpeg" => Some("video"),
        _ => None,
    }
}

pub fn sample_path(relative: &str) -> Option<PathBuf> {
    let binary = std::env::current_exe().ok()?;
    let source = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
    let root = binary.parent()?;
    let mut choices = vec![root.join("Samples"), root.join("classic/Samples")];
    if binary.starts_with(source.join("target")) {
        choices.push(source.parent()?.parent()?.join("Samples"));
    }
    choices
        .into_iter()
        .map(|root| root.join(relative))
        .find(|path| path.is_dir())
}

impl Browser {
    // Consume a context-menu parent exactly once. Validation failures and bridge
    // errors reopen the existing input, while a new form always starts fresh.
    fn begin_form(&mut self, kind: NewAsset) {
        let parent = self.parent_material.take();
        self.form_parent = if kind == NewAsset::Resource(".cgmi") {
            parent
        } else {
            None
        };
    }

    fn suggested_stem(&self, kind: NewAsset, object: &str) -> Option<String> {
        if kind == NewAsset::Config {
            return self.configs.get(self.config).map(|c| c.file.clone());
        }
        if kind == NewAsset::Resource(".xlsx") && self.folder.starts_with(self.root.join("Xlsx")) {
            return Some("Test".into());
        }
        if kind == NewAsset::Resource(".cgmi")
            && let Some(stem) = self.form_parent.as_deref().and_then(Path::file_stem)
        {
            return Some(format!("{}_实例", stem.to_string_lossy()));
        }
        Some(kind.suggest(object))
    }

    fn create_command(&self, id: usize, kind: NewAsset, name: &str) -> Result<Value, &'static str> {
        let mut command = json!({"op":"createAsset","id":id,"type":kind.command(),"directory":self.folder,"name":name});
        match kind {
            NewAsset::Config => {
                command["config"] = json!(self.configs.get(self.config).map(|c| &c.class));
            }
            NewAsset::Resource(ext) => {
                command["extension"] = json!(ext);
                if ext == ".cgmi"
                    && let Some(parent) = &self.form_parent
                {
                    if !parent.is_absolute() || resource_extension(parent) != Some(".cgmat") {
                        return Err("请右键选择项目中的 .cgmat 父材质。");
                    }
                    command["parentMaterial"] = json!(parent);
                }
            }
            _ => {}
        }
        Ok(command)
    }

    pub fn load(&mut self, doc: &Document) {
        let mut root = doc.project_root.join("Assets");
        if doc.project_root.as_os_str().is_empty() || !root.is_dir() {
            root = doc
                .path
                .parent()
                .map(PathBuf::from)
                .or_else(|| sample_path(""))
                .unwrap_or_default();
        }
        self.embedded = doc.path.as_os_str().is_empty() && doc.project_root.as_os_str().is_empty();
        self.pending = None;
        self.parent_material = None;
        self.form_parent = None;
        self.configs.clear();
        self.root = root.clone();
        self.folders = folders(&root);
        self.go(root);
    }

    pub fn go(&mut self, path: PathBuf) {
        self.scroll = UniformListScrollHandle::new();
        self.reveal.set(None);
        self.folder = path;
        self.filter.clear();
        self.refresh();
    }

    pub fn refresh(&mut self) {
        self.folders = folders(&self.root);
        self.files = fs::read_dir(&self.folder)
            .into_iter()
            .flatten()
            .flatten()
            .filter_map(|entry| {
                let title = entry.file_name().to_string_lossy().into_owned();
                let kind = entry.file_type().ok()?;
                if title.starts_with('.')
                    || (title.starts_with("~$") && title.to_ascii_lowercase().ends_with(".xlsx"))
                    || title.ends_with(".meta")
                    || title.ends_with(".tmp")
                    || kind.is_symlink()
                {
                    return None;
                }
                let path = entry.path();
                let extension = path
                    .extension()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .to_lowercase();
                let media = media_icon(&extension).filter(|_| kind.is_file());
                let (icon, openable) = if kind.is_dir() {
                    ("folder", true)
                } else if let Some(ext) = resource_extension(&path) {
                    (resource_icon(ext), true)
                } else {
                    match extension.as_str() {
                        "cgproject" | "unity" => ("layers", true),
                        "obj" | "glb" | "gltf" => ("cube", true),
                        "png" | "jpg" | "jpeg" | "bmp" | "webp" => ("image", false),
                        "cs" => ("script", true),
                        "asset" => ("props", false),
                        "rs" | "hlsl" | "lua" => ("script", false),
                        "mat" => ("sphere", false),
                        _ => (media.unwrap_or("file"), false),
                    }
                };
                Some(Entry {
                    path,
                    title,
                    icon,
                    openable,
                    media: media.is_some(),
                })
            })
            .collect();
        self.files
            .sort_by_key(|e| (e.icon != "folder", e.title.to_lowercase()));
    }

    pub fn location(&self) -> String {
        if self.embedded {
            return "场景  /  网格".into();
        }
        let name = self.root.file_name().unwrap_or_default().to_string_lossy();
        let suffix = self
            .folder
            .strip_prefix(&self.root)
            .unwrap_or(Path::new(""))
            .to_string_lossy()
            .replace('\\', "  /  ");
        if suffix.is_empty() {
            name.to_string()
        } else {
            format!("{name}  /  {suffix}")
        }
    }
}

impl Studio {
    pub fn begin_asset(&mut self, kind: NewAsset) {
        if self.doc.project_root.as_os_str().is_empty() {
            self.error("请先通过「文件」打开或新建项目，再向 Assets 添加资源。");
            return;
        }
        self.display_bottom(false);
        let Some(object) = self.doc.nodes.get(self.doc.id) else {
            return;
        };
        if kind == NewAsset::Prefab && matches!(object.source.as_str(), "camera" | "light") {
            self.error("请先选择普通对象或对象组，再保存为预制体。");
            return;
        }
        self.wide = false;
        let browser = &mut self.session.assets;
        if browser.embedded || !browser.folder.starts_with(&browser.root) {
            browser.go(browser.root.clone());
        }
        browser.embedded = false;
        browser.filter.clear();
        self.session.selected_asset = None;
        browser.begin_form(kind);
        let Some(base) = browser.suggested_stem(kind, &object.name) else {
            return;
        };
        let mut suggested = base.clone();
        let mut n = 1;
        let directory = &browser.folder;
        while directory
            .join(format!("{suggested}{}", kind.extension()))
            .exists()
            || directory
                .join(format!("{suggested}{}.meta", kind.extension()))
                .exists()
        {
            suggested = format!("{base}{n}");
            n += 1;
        }
        self.status = match kind {
            NewAsset::Config => format!(
                "{}    ·    {}    ·    单击类型可切换配置模板",
                browser.location(),
                browser.configs[browser.config].class
            ),
            NewAsset::Bindings => format!(
                "生成脚本并挂到「{}」，自动绑定本节点和子节点的 UI 组件。",
                object.name
            ),
            NewAsset::Script => "脚本名即类名。双击脚本可编辑，右键可挂载到选中对象。".into(),
            NewAsset::ScriptAttach => format!(
                "旋转组件模板    ·    创建后挂载到「{}」，可在检视面板调整转速与轴向。",
                object.name
            ),
            NewAsset::Folder => format!("在 {} 中创建子文件夹。", browser.location()),
            NewAsset::Prefab => {
                format!("保存「{}」及其子对象，双击预制体可创建实例。", object.name)
            }
            NewAsset::Resource(".cgmi") => {
                match browser.form_parent.as_deref().and_then(Path::file_name) {
                    Some(parent) => format!(
                        "以「{}」为父材质创建实例，双击可编辑，右键可应用。",
                        parent.to_string_lossy()
                    ),
                    None => "创建空白材质实例。双击可编辑，右键可应用到选中对象。".into(),
                }
            }
            NewAsset::Resource(".cgmat") => {
                "创建材质。双击可编辑，右键可应用到选中对象或创建材质实例。".into()
            }
            NewAsset::Resource(".xlsx") if browser.folder.starts_with(browser.root.join("Xlsx")) => {
                "使用 Unity 三行表头模板。保存后自动生成 C# 查询代码，文件名请用字母、数字、中文或下划线。".into()
            }
            NewAsset::Resource(".prefab") => {
                "创建空白预制体。如需保存选中对象，请在层级中右键选择「保存为预制体」。".into()
            }
            NewAsset::Resource(_) => format!("在 {} 中新建{}。", browser.location(), kind.title()),
        };
        self.failed = false;
        self.begin_text(Field::NewAsset(kind), suggested);
    }

    pub fn create_asset(&mut self, kind: NewAsset, value: String) {
        if self.loading || self.saving || self.session.busy || self.session.playing {
            return;
        }
        let name = match kind.validate(&value) {
            Ok(stem) => stem,
            Err(reason) => {
                self.error(reason);
                self.begin_text(Field::NewAsset(kind), value);
                return;
            }
        };
        let browser = &mut self.session.assets;
        if browser.parent_material.is_some() {
            browser.begin_form(kind);
        }
        let command = match browser.create_command(self.doc.id, kind, name) {
            Ok(cmd) => cmd,
            Err(reason) => {
                self.error(reason);
                self.begin_text(Field::NewAsset(kind), value);
                return;
            }
        };
        browser.pending = Some((kind, value));
        self.session.text = None;
        self.status = "正在创建资源…".into();
        self.request(command);
    }

    pub fn created_asset(&mut self, path: &Path) {
        let browser = &mut self.session.assets;
        let kind = browser.pending.take().map(|(k, _)| k);
        browser.form_parent = None;
        browser.parent_material = None;
        let Some(folder) = path.parent() else {
            return;
        };
        browser.embedded = false;
        browser.go(folder.into());
        self.session.selected_asset = browser.files.iter().position(|entry| entry.path == path);
        browser.reveal.set(self.session.selected_asset);
        let name = path.file_name().unwrap_or_default().to_string_lossy();
        self.log(match kind {
            Some(NewAsset::Config) => {
                format!("已创建 {name}，可在匹配的脚本字段中选择。")
            }
            Some(NewAsset::ScriptAttach | NewAsset::Bindings) => format!(
                "已创建 {name} 并挂载到「{}」。双击可编辑，撤销挂载会保留脚本文件。",
                self.doc.nodes[self.doc.id].name
            ),
            Some(NewAsset::Script) => format!("已创建 {name}。双击可编辑，拖到层级对象上可挂载。"),
            Some(NewAsset::Resource(".cgmi" | ".cgmat")) => {
                format!("已创建 {name}。双击可编辑，右键可应用到选中对象。")
            }
            Some(NewAsset::Resource(".cgs")) => format!("已创建 {name}。双击可打开场景。"),
            Some(NewAsset::Resource(".prefab")) => {
                format!("已创建空白预制体 {name}。双击可创建实例。")
            }
            Some(NewAsset::Resource(_)) => format!("已创建 {name}。双击可编辑。"),
            Some(NewAsset::Prefab) => format!("已保存 {name}，双击可创建实例。"),
            _ => format!("已创建文件夹   {name}"),
        });
    }
}

#[cfg(test)]
mod tests {
    use super::NewAsset::*;
    use super::{Browser, RESOURCES, resource_extension, resource_icon};
    use std::path::Path;

    #[test]
    fn media_files_are_distinct_from_folders_and_mixer_documents() {
        let root = std::env::temp_dir().join(format!("cuiguang-media-{}", std::process::id()));
        std::fs::create_dir(&root).unwrap();
        std::fs::create_dir(root.join("目录.mp4")).unwrap();
        for name in [
            "音效.WAV",
            "片头.Mp4",
            "音乐.m4a",
            "混音.cgaudio",
            "笔记.txt",
        ] {
            std::fs::write(root.join(name), []).unwrap();
        }
        let mut browser = Browser::default();
        browser.go(root.clone());
        std::fs::remove_dir_all(root).unwrap();
        let media: Vec<_> = browser.files.iter().filter(|e| e.media).collect();
        assert_eq!(media.len(), 3);
        assert!(
            media
                .iter()
                .any(|e| e.title == "音效.WAV" && e.icon == "audio")
        );
        assert!(
            media
                .iter()
                .any(|e| e.title == "音乐.m4a" && e.icon == "audio")
        );
        assert!(
            media
                .iter()
                .any(|e| e.title == "片头.Mp4" && e.icon == "video")
        );
    }

    #[test]
    fn workbook_template_is_scoped_to_project_xlsx_folder() {
        let mut browser = Browser::default();
        browser.root = "Project/Assets".into();
        browser.folder = browser.root.join("Xlsx/Skills");
        assert_eq!(
            browser.suggested_stem(Resource(".xlsx"), "").unwrap(),
            "Test"
        );
        browser.folder = browser.root.join("Other");
        assert_eq!(
            browser.suggested_stem(Resource(".xlsx"), "").unwrap(),
            "新建Excel 工作簿"
        );
    }

    #[test]
    fn classic_resources_have_distinct_extensions_and_native_templates() {
        let mut suffixes = std::collections::HashSet::new();
        let browser = Browser::default();
        assert_eq!(RESOURCES.len(), 27);
        for &(ext, label, group) in RESOURCES {
            assert!(suffixes.insert(ext));
            assert!(ext.starts_with('.') && !label.is_empty() && !group.is_empty());
            assert_ne!(resource_icon(ext), "file");
            let kind = Resource(ext);
            assert_eq!(kind.extension(), ext);
            assert_eq!(kind.suggest("Player"), format!("新建{label}"));
            let file = format!("目录.01/资源 02{}", ext.to_ascii_uppercase());
            assert_eq!(resource_extension(Path::new(&file)), Some(ext));
            assert_eq!(
                kind.validate(Path::new(&file).file_name().unwrap().to_str().unwrap()),
                Ok("资源 02")
            );
            let command = browser.create_command(7, kind, "资源 02").unwrap();
            assert_eq!(command["type"], "resource");
            assert_eq!(command["extension"], ext);
            assert!(command.get("parentMaterial").is_none());
        }
        for ignored in [
            "空白.cs",
            "纹理.png",
            "资源.cgmat.meta",
            "资源.cgmat.tmp",
            "项目.cgproject",
            "未知.cgbad",
        ] {
            assert!(resource_extension(Path::new(ignored)).is_none());
        }
        assert!(Resource(".cs").validate("Probe").is_err());
        assert_eq!(Resource(".prefab").command(), "resource");
        assert_eq!(Prefab.command(), "prefab");
    }

    #[test]
    fn material_instance_retry_preserves_parent_without_leaking_to_next_form() {
        let template = Resource(".cgmi");
        let parent = std::env::temp_dir().join("角色材质.CGMAT");
        let mut browser = Browser::default();
        browser.parent_material = Some(parent.clone());
        browser.begin_form(template);
        assert_eq!(
            browser.suggested_stem(template, "").as_deref(),
            Some("角色材质_实例")
        );
        assert!(template.validate("../test").is_err());
        for name in ["已有文件", "修正名称"] {
            let cmd = browser.create_command(1, template, name).unwrap();
            assert_eq!(cmd["parentMaterial"].as_str(), parent.to_str());
        }
        browser.begin_form(template);
        assert_eq!(
            browser.suggested_stem(template, "").as_deref(),
            Some("新建材质实例")
        );
        assert!(
            browser
                .create_command(1, template, "独立")
                .unwrap()
                .get("parentMaterial")
                .is_none()
        );
        browser.parent_material = Some(parent.with_extension("cgmi"));
        browser.begin_form(template);
        assert!(browser.create_command(1, template, "无效父材质").is_err());
    }

    #[test]
    fn names_are_single_components_and_preserve_unicode() {
        for name in [
            "", " ", ".hidden", "a/child", "a\\b", "a:b", "bad.", "bad*", "..",
        ] {
            assert!(Folder.validate(name).is_err());
        }
        assert_eq!(Script.validate("旋转组件.CS"), Ok("旋转组件"));
        assert_eq!(Config.validate("角色配置.asset"), Ok("角色配置"));
        assert_eq!(Bindings.suggest("登录 / 界面!"), "UI登录界面Bindings");
        assert!(Bindings.validate("invalid name").is_err());
        assert_eq!(Prefab.validate("石灯 1.prefab"), Ok("石灯 1"));
        assert_eq!(Prefab.suggest("石灯/一号"), "石灯_一号");
        assert!(ScriptAttach.validate("0Game").is_err());
        assert!(Script.validate("Player Input").is_err());
        assert!(Script.validate(".cs").is_err());
        assert!(Folder.validate(&"🚀".repeat(81)).is_err());
    }
}

fn folders(root: &Path) -> Vec<PathBuf> {
    let mut children: Vec<_> = fs::read_dir(root)
        .into_iter()
        .flatten()
        .flatten()
        .filter(|item| {
            item.file_type().is_ok_and(|t| t.is_dir())
                && !item.file_name().to_string_lossy().starts_with('.')
        })
        .map(|item| item.path())
        .collect();
    children.sort();
    children
}
