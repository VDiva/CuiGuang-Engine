mod field;
mod library;
mod view;

use crate::{open_editor, viewport};
use field::InputBox;
use gpui::{
    App, Bounds, Context, Entity, FocusHandle, Image, ImageFormat, KeyDownEvent, TitlebarOptions,
    Window, WindowBounds, WindowOptions, prelude::*, px, size,
};
pub(crate) use library::project_file;
use library::{Library, default_folder};
use std::{
    path::{Path, PathBuf},
    sync::Arc,
};

pub(crate) fn remember(path: &Path) -> Result<(), String> {
    Library::load().remember(path)
}

pub(crate) fn open(cx: &mut App, create: bool) {
    open_with_message(cx, create, String::new());
}

pub(crate) fn open_with_message(cx: &mut App, create: bool, error: String) {
    let bounds = Bounds::centered(None, size(px(1100.), px(746.)), cx);
    cx.open_window(
        WindowOptions {
            window_bounds: Some(WindowBounds::Windowed(bounds)),
            window_min_size: Some(size(px(884.), px(640.))),
            titlebar: Some(TitlebarOptions {
                title: Some("淬光 Studio    /    项目中心".into()),
                appears_transparent: true,
                ..Default::default()
            }),
            ..Default::default()
        },
        move |w, cx| {
            cx.new(|cx| {
                let mut hub = Hub::new(create, w, cx);
                hub.error = error;
                hub
            })
        },
    )
    .detach_and_log_err(cx);
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Template {
    Two,
    Three,
}

impl Template {
    fn key(self) -> &'static str {
        match self {
            Self::Two => "2d",
            Self::Three => "3d",
        }
    }
    fn title(self) -> &'static str {
        match self {
            Self::Two => "2D",
            Self::Three => "3D",
        }
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
enum Pipeline {
    #[default]
    BuiltIn,
    Urp,
    Hdrp,
    Toon,
}

impl Pipeline {
    const ALL: [Self; 4] = [Self::BuiltIn, Self::Urp, Self::Hdrp, Self::Toon];

    fn key(self) -> &'static str {
        match self {
            Self::BuiltIn => "BuiltIn",
            Self::Urp => "URP",
            Self::Hdrp => "HDRP",
            Self::Toon => "Toon",
        }
    }

    fn step(self, down: bool) -> Self {
        let i = self as usize;
        let last = Self::ALL.len() - 1;
        Self::ALL[if down {
            (i + 1).min(last)
        } else {
            i.saturating_sub(1)
        }]
    }
}

struct Hub {
    focus: FocusHandle,
    library: Library,
    search: Entity<InputBox>,
    name: Entity<InputBox>,
    location: Entity<InputBox>,
    art: [Arc<Image>; 2],
    create: bool,
    template: Template,
    pipeline: Pipeline,
    pipeline_focus: FocusHandle,
    // Arrow navigation in the open menu does not commit until confirmed.
    pipeline_menu: Option<Pipeline>,
    pinned: bool,
    busy: bool,
    error: String,
}

fn target(location: &str, name: &str) -> Result<PathBuf, String> {
    let base = Path::new(location.trim());
    if !base.is_absolute() {
        return Err("请选择或输入完整的保存位置。".into());
    }
    if base.is_file() {
        return Err("保存位置需要是文件夹。".into());
    }
    if name.trim().is_empty() {
        return Err("请输入项目名称。".into());
    }
    if name.trim() != name
        || name.ends_with('.')
        || name.to_ascii_lowercase().ends_with(".meta")
        || name.to_ascii_lowercase().ends_with(".tmp")
        || name.contains(['\\', '/', ':', '*', '?', '"', '<', '>', '|'])
        || name.chars().any(char::is_control)
        || name.encode_utf16().count() > 110
    {
        return Err("项目名称无效，请检查长度、特殊字符、首尾空格及 .meta 或 .tmp 后缀。".into());
    }
    let stem = name
        .split('.')
        .next()
        .unwrap_or("")
        .trim_end()
        .to_ascii_uppercase();
    if matches!(
        stem.as_str(),
        "CON" | "AUX" | "PRN" | "NUL" | "CONIN$" | "CONOUT$"
    ) || stem
        .strip_prefix("COM")
        .or_else(|| stem.strip_prefix("LPT"))
        .is_some_and(|s| {
            matches!(s, "¹" | "²" | "³") || (s.len() == 1 && s.as_bytes()[0].is_ascii_digit())
        })
    {
        return Err("该名称是 Windows 保留名称。".into());
    }
    let directory = base.join(name);
    if directory
        .try_exists()
        .map_err(|e| format!("无法检查保存位置，{e}"))?
    {
        return Err("同名目录或文件已存在，请换个项目名称或保存位置。".into());
    }
    Ok(directory)
}

fn create_project(path: PathBuf, kind: Template, pipeline: Pipeline) -> Result<PathBuf, String> {
    let output = viewport::bridge()
        .and_then(|mut cmd| {
            cmd.arg("--create-project")
                .arg(&path)
                .arg(kind.key())
                .arg(pipeline.key())
                .output()
        })
        .map_err(|e| format!("启动项目创建工具失败，{e}"))?;
    let line = String::from_utf8_lossy(&output.stdout);
    let reply = line
        .lines()
        .rev()
        .find_map(|s| {
            serde_json::from_str::<serde_json::Value>(s.trim_start_matches('\u{feff}')).ok()
        })
        .ok_or("项目创建工具没有返回结果，请确认已正确安装 Studio。")?;
    if !output.status.success() || reply["ok"] != true {
        return Err(reply["message"]
            .as_str()
            .unwrap_or("创建项目失败，请检查保存位置。")
            .to_string());
    }
    project_file(Path::new(reply["path"].as_str().ok_or("未收到项目路径。")?))
}

impl Hub {
    fn new(create: bool, w: &mut Window, cx: &mut Context<Self>) -> Self {
        let focus = cx.focus_handle();
        focus.focus(w, cx);
        cx.observe_window_activation(w, |s, w, cx| {
            if w.is_window_active() && !s.busy {
                s.library = Library::load();
                cx.notify();
            } else if s.pipeline_menu.take().is_some() {
                cx.notify();
            }
        })
        .detach();
        let name = cx.new(|cx| InputBox::new(String::new(), "输入项目名称", cx));
        let location = cx.new(|cx| {
            InputBox::new(
                default_folder().to_string_lossy().into_owned(),
                "选择项目的父目录",
                cx,
            )
        });
        let search = cx.new(|cx| InputBox::new(String::new(), "搜索项目名称或路径", cx));
        for field in [&name, &location, &search] {
            cx.observe(field, |s, _, cx| {
                s.error.clear();
                cx.notify()
            })
            .detach();
        }
        let mut hub = Self {
            focus,
            library: Library::load(),
            name,
            location,
            search,
            art: [
                include_bytes!("forest.svg").as_slice(),
                include_bytes!("island.svg").as_slice(),
            ]
            .map(|data| Arc::new(Image::from_bytes(ImageFormat::Svg, data.to_vec()))),
            create: false,
            template: Template::Three,
            pipeline: Pipeline::default(),
            pipeline_focus: cx.focus_handle(),
            pipeline_menu: None,
            pinned: false,
            busy: false,
            error: String::new(),
        };
        if create {
            hub.choose(Template::Three, w, cx);
        }
        hub
    }

    fn choose(&mut self, template: Template, w: &mut Window, cx: &mut Context<Self>) {
        if self.busy {
            return;
        }
        self.error.clear();
        self.template = template;
        self.pipeline_menu = None;
        if !self.create {
            self.pipeline = Pipeline::default();
            let base = PathBuf::from(self.location.read(cx).text());
            let mut name = "New Project".to_owned();
            for i in 1..=999 {
                if !base.join(&name).exists() {
                    break;
                }
                name = format!("New Project {i}");
            }
            self.name.update(cx, |input, cx| input.set(name, cx));
        }
        self.create = true;
        self.name
            .update(cx, |input, cx| input.activate(true, w, cx));
        cx.notify();
    }

    fn back(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        if self.busy {
            return;
        }
        self.focus.focus(w, cx);
        self.error.clear();
        self.create = false;
        self.pipeline_menu = None;
        cx.notify();
    }

    fn select_pipeline(&mut self, value: Pipeline, w: &mut Window, cx: &mut Context<Self>) {
        self.pipeline = value;
        self.pipeline_menu = None;
        self.focus.focus(w, cx);
        cx.notify();
    }

    fn launch(&mut self, path: &Path, w: &mut Window, cx: &mut Context<Self>) {
        if self.busy {
            return;
        }
        let file = match project_file(path) {
            Ok(file) => file,
            Err(error) => {
                self.error = error;
                cx.notify();
                return;
            }
        };
        self.busy = true;
        let job = open_editor(cx, file.to_string_lossy().into_owned(), None, None);
        cx.spawn_in(w, async move |this, cx| {
            let result = job.await;
            let _ = this.update_in(cx, |s, w, cx| match result {
                Ok(_) => w.remove_window(),
                Err(e) => {
                    s.busy = false;
                    s.error = format!("无法打开场景编辑器   {e}");
                    cx.notify();
                }
            });
        })
        .detach();
        cx.notify();
    }

    fn submit(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        if self.busy {
            return;
        }
        let path = match target(self.location.read(cx).text(), self.name.read(cx).text()) {
            Ok(path) => path,
            Err(e) => {
                self.error = e;
                cx.notify();
                return;
            }
        };
        self.focus.focus(w, cx);
        self.busy = true;
        self.error.clear();
        let template = self.template;
        let pipeline = self.pipeline;
        let job = cx
            .background_executor()
            .spawn(async move { create_project(path, template, pipeline) });
        cx.spawn_in(w, async move |this, cx| {
            let result = job.await;
            let _ = this.update_in(cx, |s, w, cx| {
                s.busy = false;
                match result {
                    Ok(file) => s.launch(&file, w, cx),
                    Err(e) => {
                        s.error = e;
                        cx.notify();
                    }
                }
            });
        })
        .detach();
        cx.notify();
    }

    fn pick(&mut self, folder: bool, w: &mut Window, cx: &mut Context<Self>) {
        if self.busy {
            return;
        }
        let location = self.create;
        let task = cx.prompt_for_paths(gpui::PathPromptOptions {
            files: !folder,
            directories: folder,
            multiple: false,
            prompt: Some(
                if location {
                    "选择保存位置"
                } else if folder {
                    "打开项目文件夹"
                } else {
                    "打开 .cgproject 项目文件"
                }
                .into(),
            ),
        });
        cx.spawn_in(w, async move |this, cx| {
            let result = task.await;
            let _ = this.update_in(cx, |s, w, cx| {
                match result {
                    Ok(Ok(Some(files))) if !files.is_empty() => {
                        if location {
                            s.location.update(cx, |input, cx| {
                                input.set(files[0].to_string_lossy().into_owned(), cx)
                            });
                            s.focus.focus(w, cx);
                        } else {
                            s.launch(&files[0], w, cx);
                        }
                    }
                    Ok(Ok(_)) => {}
                    _ => s.error = "无法打开系统文件选择器。".into(),
                }
                cx.notify();
            });
        })
        .detach();
    }

    fn matches(&self, cx: &App) -> Vec<usize> {
        let query = self.search.read(cx).text().trim().to_lowercase();
        self.library
            .entries
            .iter()
            .enumerate()
            .filter(|(_, entry)| {
                (!self.pinned || entry.pinned)
                    && (query.is_empty()
                        || entry.name.to_lowercase().contains(&query)
                        || entry.path.to_string_lossy().to_lowercase().contains(&query))
            })
            .map(|(i, _)| i)
            .collect()
    }

    fn key(&mut self, e: &KeyDownEvent, w: &mut Window, cx: &mut Context<Self>) {
        if self.busy
            || [&self.name, &self.location, &self.search]
                .iter()
                .any(|f| f.read(cx).composing())
        {
            return;
        }
        let key = &e.keystroke;
        let picker = self.create && self.pipeline_focus.is_focused(w);
        if let Some(active) = self.pipeline_menu {
            match key.key.as_str() {
                "up" | "down" => self.pipeline_menu = Some(active.step(key.key == "down")),
                "home" => self.pipeline_menu = Some(Pipeline::BuiltIn),
                "end" => self.pipeline_menu = Some(Pipeline::Toon),
                "enter" | "space" => self.select_pipeline(active, w, cx),
                "escape" | "tab" => self.pipeline_menu = None,
                _ => return,
            }
            cx.notify();
            if key.key != "tab" {
                return;
            }
        }
        match (key.modifiers.control, key.key.as_str()) {
            (true, "n") if !self.create => self.choose(Template::Three, w, cx),
            (true, "o") if !self.create => self.pick(key.modifiers.shift, w, cx),
            (true, "f") if !self.create => self.search.update(cx, |f, cx| f.activate(true, w, cx)),
            (_, "escape") if self.create => self.back(w, cx),
            (_, "escape") => {
                self.search.update(cx, |f, cx| f.set(String::new(), cx));
                self.focus.focus(w, cx);
                self.error.clear();
            }
            (_, "tab") if self.create => {
                let name = self.name.read(cx).focused(w);
                let location = self.location.read(cx).focused(w);
                match key.modifiers.shift {
                    false if name => self.location.update(cx, |f, cx| f.activate(true, w, cx)),
                    false if location => self.pipeline_focus.focus(w, cx),
                    true if picker => self.location.update(cx, |f, cx| f.activate(true, w, cx)),
                    true if !location => self.pipeline_focus.focus(w, cx),
                    _ => self.name.update(cx, |f, cx| f.activate(true, w, cx)),
                }
            }
            (_, "enter" | "space" | "up" | "down") if picker => {
                self.pipeline_menu = Some(self.pipeline);
            }
            (_, "enter") if self.create => self.submit(w, cx),
            (_, "enter") if self.search.read(cx).focused(w) => {
                if let Some(&i) = self.matches(cx).first() {
                    let path = self.library.entries[i].path.clone();
                    self.launch(&path, w, cx);
                }
            }
            _ => return,
        }
        cx.notify();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pipeline_menu_matches_project_creation_tokens() {
        assert_eq!(Pipeline::default(), Pipeline::BuiltIn);
        assert_eq!(
            Pipeline::ALL.map(Pipeline::key),
            ["BuiltIn", "URP", "HDRP", "Toon"]
        );
        for (i, value) in Pipeline::ALL.into_iter().enumerate() {
            assert_eq!(value.step(true), Pipeline::ALL[(i + 1).min(3)]);
            assert_eq!(value.step(false), Pipeline::ALL[i.saturating_sub(1)]);
        }
    }

    #[test]
    fn project_name_cannot_escape_or_overwrite() {
        let base = std::env::temp_dir();
        let parent = base.to_str().unwrap();
        for invalid in [
            "",
            ".",
            "..",
            "CON.txt",
            "com1",
            "LPT².txt",
            "World.META",
            "Test.tmp",
            "项目.",
            " A",
            "A ",
            "A/B",
            "D:\\外部",
            "test?",
        ] {
            assert!(target(parent, invalid).is_err(), "{invalid}");
        }
        assert!(target("relative", "Demo").is_err());
        let leaf = format!("中文项目 {}", std::process::id());
        assert_eq!(target(parent, &leaf).unwrap(), base.join(&leaf));
        assert!(
            target(
                base.parent().unwrap().to_str().unwrap(),
                base.file_name().unwrap().to_str().unwrap()
            )
            .is_err()
        );
    }
}
