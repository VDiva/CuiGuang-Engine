use super::*;
mod tree;
mod organize;
pub use organize::{AssetOp, Shortcuts};
use std::{fs, path::Path};
pub use tree::{ASSET_TYPES, Tree};

const UI_SCRIPT_FOLDER: &str = "Auto/AutoScript";

// Mirrors AssetCatalog.assetKinds. C# files retain their dedicated template and
// attach actions. The .prefab template creates an empty asset without a selection.
pub const RESOURCES: &[(&str, &str, &str)] = &[
    (".cgs", "场景", "基础"),
    (".prefab", "预制体", "基础"),
    (".cgbp", "事件蓝图", "基础"),
    (".cgmat", "材质", "基础"),
    (".cgmi", "材质实例", "基础"),
    (".cgclip", "动画序列", "动画与演出"),
    (".cgstate", "动画控制器", "动画与演出"),
    (".cganim", "角色动画", "动画与演出"),
    (".cgrig2d", "2D 骨骼角色", "动画与演出"),
    (".cgtimeline", "时间轴", "动画与演出"),
    (".cgui", "UI 界面", "界面与特效"),
    (".cg2d", "2D 工程", "界面与特效"),
    (".cgfx", "粒子特效", "界面与特效"),
    (".cgvolume", "后处理配置", "界面与特效"),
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

pub(crate) fn resource_label(extension: &str) -> Option<&'static str> {
    RESOURCES
        .iter()
        .find(|item| item.0 == extension)
        .map(|item| item.1)
}

fn resource_icon(extension: &str) -> &'static str {
    match extension {
        ".cgs" | ".cgworld" | ".cgplay" | ".cgbt" => "layers",
        ".cgstate" | ".cgrig2d" => "animation",
        ".prefab" | ".cgphys" => "wire",
        ".cgmat" | ".cgmi" => "sphere",
        ".cgclip" => "play",
        ".cgtimeline" => "history",
        ".cginput" | ".cgskill" | ".cganim" => "game",
        ".cgui" | ".cg2d" => "focus",
        ".cgfx" | ".cgvolume" => "light",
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
    Rename,
    Folder,
    Fbx,
    Script,
    ScriptAttach,
    Config,
    Bindings,
    Prefab,
    UiPrefab,
    Resource(&'static str),
}

impl NewAsset {
    pub fn title(self) -> &'static str {
        match self {
            Self::Rename => "重命名",
            Self::Folder => "新建文件夹",
            Self::Fbx => "FBX 模型",
            Self::Script => "新建 C# 脚本",
            Self::ScriptAttach => "新建并挂载脚本",
            Self::Bindings => "UI 绑定脚本",
            Self::Config => "配置",
            Self::Prefab => "保存预制体",
            Self::UiPrefab => "UI 预制体",
            Self::Resource(".prefab") => "空白预制体",
            Self::Resource(ext) => resource_label(ext).unwrap_or("资源"),
        }
    }

    fn command(self) -> &'static str {
        match self {
            Self::Rename => "rename",
            Self::Folder => "folder",
            Self::Fbx => "fbx",
            Self::Script => "script",
            Self::ScriptAttach => "scriptAttach",
            Self::Bindings => "uiBindings",
            Self::Config => "config",
            Self::Prefab => "prefab",
            Self::UiPrefab => "uiPrefab",
            Self::Resource(_) => "resource",
        }
    }

    pub fn extension(self) -> &'static str {
        match self {
            Self::Folder | Self::Rename => "",
            Self::Fbx => ".fbx",
            Self::Script | Self::ScriptAttach | Self::Bindings => ".cs",
            Self::Config => ".asset",
            Self::Prefab | Self::UiPrefab => ".prefab",
            Self::Resource(ext) => ext,
        }
    }

    fn suggest(self, object: &str) -> String {
        match self {
            Self::Rename => object.to_owned(),
            Self::Folder => "新建文件夹".into(),
            Self::Fbx => "新建模型".into(),
            Self::Script | Self::ScriptAttach => "NewBehaviourScript".into(),
            Self::Config => "NewConfig".into(),
            Self::UiPrefab => "NewPanel".into(),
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
        if matches!(
            self,
            Self::Script | Self::ScriptAttach | Self::Bindings | Self::UiPrefab
        ) && (stem.starts_with(|c: char| c.is_ascii_digit())
            || stem
                .chars()
                .any(|c| c.is_ascii() && c != '_' && !c.is_ascii_alphanumeric()))
        {
            return Err("请输入有效的 C# 类名，例如 PlayerController。");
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
    pub tree: Tree,
    pub shortcuts: Shortcuts,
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

    fn creation_folder(&self, kind: NewAsset) -> PathBuf {
        if kind == NewAsset::Bindings {
            self.root.join(UI_SCRIPT_FOLDER)
        } else {
            self.folder.clone()
        }
    }

    fn suggested_name(&self, kind: NewAsset, object: &str) -> Option<String> {
        let base = self.suggested_stem(kind, object)?;
        let mut suggested = base.clone();
        let mut n = 1;
        let directory = self.creation_folder(kind);
        let occupied = |name: &str| {
            let exists = |folder: &Path, ext: &str| {
                folder.join(format!("{name}{ext}")).exists()
                    || folder.join(format!("{name}{ext}.meta")).exists()
            };
            exists(&directory, kind.extension())
                || (kind == NewAsset::UiPrefab
                    && (exists(&self.root.join(UI_SCRIPT_FOLDER).join("UI"), ".g.cs")
                        || exists(&self.root.join("Scripts/UI"), ".Fun.cs")))
        };
        while occupied(&suggested) {
            suggested = format!("{base}{n}");
            n += 1;
        }
        Some(suggested)
    }

    fn create_command(&self, id: usize, kind: NewAsset, name: &str) -> Result<Value, &'static str> {
        let mut command = json!({"op":"createAsset","id":id,"type":kind.command(),"directory":self.creation_folder(kind),"name":name});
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
        if root != self.root {
            self.tree.reset_root();
            self.shortcuts = Shortcuts::load(&root);
            self.root = root.clone();
            self.folder = root;
        }
        self.go(self.folder.clone());
    }

    fn read_entries(folder: &Path, folders_only: bool) -> Vec<Entry> {
        let mut entries: Vec<_> = fs::read_dir(folder)
            .into_iter()
            .flatten()
            .flatten()
            .filter_map(|entry| {
                let kind = entry.file_type().ok()?;
                if folders_only && !kind.is_dir() {
                    return None;
                }
                let title = entry.file_name().to_string_lossy().into_owned();
                if !tree::visible(&entry, &title) {
                    return None;
                }
                let path = entry.path();
                let extension = path
                    .extension()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .to_ascii_lowercase();
                let media = media_icon(&extension).filter(|_| kind.is_file());
                let (icon, openable) = if kind.is_dir() {
                    ("folder", true)
                } else if let Some(ext) = resource_extension(&path) {
                    (resource_icon(ext), true)
                } else {
                    match extension.as_str() {
                        "cgproject" => ("layers", true),
                        "obj" | "glb" | "gltf" | "fbx" | "cgmodel" => ("cube", true),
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
        entries.sort_by_cached_key(|e| (e.icon != "folder", e.title.to_lowercase()));
        entries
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
        if !browser.filter.is_empty() {
            browser.filter.clear();
            browser.tree.expanded_models.clear();
        }
        self.session.selected_asset = None;
        browser.begin_form(kind);
        let Some(suggested) = browser.suggested_name(kind, &object.name) else {
            return;
        };
        self.status = match kind {
            NewAsset::Rename => "输入资源名称，Enter 确认，Esc 取消。".into(),
            NewAsset::Config => format!(
                "{}    ·    {}    ·    单击类型可切换配置模板",
                browser.location(),
                browser.configs[browser.config].class
            ),
            NewAsset::Bindings => format!(
                "在 Assets/{UI_SCRIPT_FOLDER} 生成脚本并挂到「{}」，自动绑定本节点和子节点的 UI 组件。",
                object.name
            ),
            NewAsset::Script => "脚本名即类名。双击脚本可编辑，右键可挂载到选中对象。".into(),
            NewAsset::ScriptAttach if !self.doc.group.is_empty() =>
                format!("创建脚本并挂载到所选 {} 个对象。",self.doc.group.len()),
            NewAsset::ScriptAttach => format!(
                "创建仅含 Start 和 Update 的脚本，自动挂载到「{}」。",
                object.name
            ),
            NewAsset::Folder => format!("在 {} 中创建子文件夹。", browser.location()),
            NewAsset::Fbx => format!("输入名称，按 Enter 在 {} 中创建 FBX 并打开模型工作台。", browser.location()),
            NewAsset::Prefab => {
                format!("保存「{}」及其子对象，双击预制体可创建实例。", object.name)
            }
            NewAsset::UiPrefab => format!(
                "在 {} 中创建 UI 预制体。请使用有效的 C# 类名，保存预制体时自动更新绑定代码。",
                browser.location()
            ),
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
            NewAsset::Resource(".cgvolume") => {
                "创建 JSON 后处理配置。在后处理体积中填入 Assets/ 下的配置路径即可复用。".into()
            }
            NewAsset::Resource(".cgstate") => {
                "输入名称，按 Enter 创建并打开动画控制器。保存后拖到对象上应用。".into()
            }
            NewAsset::Resource(".xlsx") if browser.folder.starts_with(browser.root.join("Xlsx")) => {
                "三行表头模板。保存后在 Assets/Auto/autoXlsx 生成查询代码和数据。文件名请用字母、数字、中文或下划线。".into()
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
        if kind == NewAsset::Rename {
            self.rename_asset(value);
            return;
        }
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

    pub fn created_asset(&mut self, path: &Path, cx: &mut Context<Self>) {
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
        if browser.single_tree() {
            browser.reveal_path(path);
        }
        if matches!(kind, Some(NewAsset::ScriptAttach | NewAsset::Bindings)) {
            self.session.selected_asset = None;
        }
        if kind == Some(NewAsset::Fbx) {
            self.open_model_studio(Some(path), cx);
            return;
        }
        if kind == Some(NewAsset::Resource(".cgstate")) {
            self.edit_resource(path, cx);
            return;
        }
        let name = path.file_name().unwrap_or_default().to_string_lossy();
        self.log(match kind {
            Some(NewAsset::Config) => {
                format!("已创建 {name}，可在匹配的脚本字段中选择。")
            }
            Some(NewAsset::ScriptAttach) if !self.doc.group.is_empty() =>
                format!("已创建 {name} 并挂载到所选 {} 个对象。撤销挂载会保留脚本文件。",self.doc.group.len()),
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
            Some(NewAsset::UiPrefab) => format!(
                "已创建 {name}。双击创建实例，修改后点击预制体的「应用」即可自动更新绑定代码。"
            ),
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
    fn ui_binding_suggestions_and_commands_use_the_generated_folder() {
        let root = std::env::temp_dir().join(format!("cuiguang-bindings-{}", std::process::id()));
        let generated = root.join("Auto/AutoScript");
        std::fs::create_dir(&root).unwrap();
        std::fs::create_dir_all(&generated).unwrap();
        std::fs::write(generated.join("UILoginBindings.cs"), []).unwrap();
        std::fs::write(generated.join("UILoginBindings1.cs.meta"), []).unwrap();
        let browser = Browser {
            folder: root.join("Scripts"),
            root,
            ..Browser::default()
        };
        let name = browser.suggested_name(Bindings, "Login").unwrap();
        let command = browser.create_command(7, Bindings, &name).unwrap();
        std::fs::remove_dir_all(&browser.root).unwrap();
        assert_eq!(name, "UILoginBindings2");
        assert_eq!(command["directory"].as_str(), generated.to_str());
        for kind in [Script, ScriptAttach] {
            let command = browser.create_command(7, kind, "Spin").unwrap();
            assert_eq!(command["directory"].as_str(), browser.folder.to_str());
        }
    }

    #[test]
    fn fbx_template_sends_the_current_folder_and_filename_without_extension() {
        let browser = Browser {
            root: "项目/Assets".into(),
            folder: "项目/Assets/角色 模型".into(),
            ..Browser::default()
        };
        assert_eq!(Fbx.extension(), ".fbx");
        assert_eq!(Fbx.suggest("Camera"), "新建模型");
        for input in ["小鹿 01", "小鹿 01.fbx", "小鹿 01.FbX"] {
            let name = Fbx.validate(input).unwrap();
            assert_eq!(
                browser.create_command(3, Fbx, name).unwrap(),
                serde_json::json!({
                    "op":"createAsset", "id":3, "type":"fbx",
                    "directory":browser.folder, "name":"小鹿 01"
                })
            );
        }
        for invalid in ["", ".fbx", "../Model", "dir\\Model", "模型*.fbx"] {
            assert!(Fbx.validate(invalid).is_err());
        }
    }

    #[test]
    fn ui_prefab_uses_the_current_folder_and_a_dedicated_template() {
        let root = std::env::temp_dir().join(format!("cuiguang-panel-{}", std::process::id()));
        let folder = root.join("界面");
        std::fs::create_dir(&root).unwrap();
        std::fs::create_dir(&folder).unwrap();
        std::fs::write(folder.join("NewPanel.prefab"), []).unwrap();
        std::fs::write(folder.join("NewPanel1.prefab.meta"), []).unwrap();
        let generated = root.join("Auto/AutoScript/UI");
        let scripts = root.join("Scripts/UI");
        std::fs::create_dir_all(&generated).unwrap();
        std::fs::create_dir_all(&scripts).unwrap();
        std::fs::write(generated.join("NewPanel2.g.cs"), []).unwrap();
        std::fs::write(scripts.join("NewPanel3.Fun.cs.meta"), []).unwrap();
        let browser = Browser {
            root,
            folder,
            ..Browser::default()
        };
        let suggested = browser.suggested_name(UiPrefab, "Camera").unwrap();
        std::fs::remove_dir_all(&browser.root).unwrap();
        assert_eq!(suggested, "NewPanel4");
        let name = UiPrefab.validate("登录界面.PREFAB").unwrap();
        assert_eq!(
            browser.create_command(7, UiPrefab, name).unwrap(),
            serde_json::json!({
                "op":"createAsset", "id":7, "type":"uiPrefab",
                "directory":browser.folder, "name":"登录界面"
            })
        );
        assert!(UiPrefab.validate("0Panel").is_err());
        assert!(UiPrefab.validate("My Panel").is_err());
        assert!(UiPrefab.validate("../Panel").is_err());
    }

    #[test]
    fn classic_resources_have_distinct_extensions_and_native_templates() {
        let mut suffixes = std::collections::HashSet::new();
        let browser = Browser::default();
        assert_eq!(RESOURCES.len(), 29);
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
