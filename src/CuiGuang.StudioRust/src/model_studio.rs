use super::*;
use std::{
    io,
    path::{Component, Path},
    process::Command,
};

#[derive(Clone, Copy, PartialEq, Eq)]
enum Workbench {
    Model,
    Rig,
}

#[derive(Debug, PartialEq, Eq)]
enum Notice {
    Saved,
    RigSettings,
    RigSaved(PathBuf, Option<usize>),
}

pub(crate) fn supported(path: &Path) -> bool {
    renderable(path)
}

pub(crate) fn native(path: &Path) -> bool {
    path.extension()
        .is_some_and(|ext| ext.eq_ignore_ascii_case("cgmodel"))
}

pub(crate) fn renderable(path: &Path) -> bool {
    path.extension()
        .and_then(|ext| ext.to_str())
        .is_some_and(|ext| {
            matches!(
                ext.to_ascii_lowercase().as_str(),
                "glb" | "gltf" | "obj" | "fbx" | "cgmodel"
            )
        })
}

// Never navigate on a relative path, a sibling of Assets, or a junction
// resolving outside the active project. Keep the original path for the UI.
fn is_project_asset(project: &Path, path: &Path) -> bool {
    let Ok(relative) = path.strip_prefix(project.join("Assets")) else {
        return false;
    };
    if !project.is_absolute()
        || !relative.components().all(
            |part| matches!(part, Component::Normal(name) if !name.to_string_lossy().contains(':')),
        )
        || !path.is_file()
    {
        return false;
    }
    let (Ok(root), Ok(file)) = (project.canonicalize(), path.canonicalize()) else {
        return false;
    };
    file.starts_with(root.join("Assets"))
}

fn request(project: &Path, model: Option<&Path>, mode: Workbench) -> io::Result<Value> {
    let op = match mode {
        Workbench::Model => "model",
        Workbench::Rig => {
            if !model.is_some_and(|file| {
                renderable(file)
                    && !file
                        .extension()
                        .is_some_and(|ext| ext.eq_ignore_ascii_case("obj"))
                    && is_project_asset(project, file)
            }) {
                return Err(io::Error::other(
                    "请在项目的 Assets 内选择 CGMODEL、FBX、GLB 或 glTF 模型。",
                ));
            }
            "rig"
        }
    };
    if model.is_some_and(|path| !supported(path) || !path.is_file()) {
        return Err(io::Error::other("请检查模型文件和格式。"));
    }
    let path = model.map(std::path::absolute).transpose()?;
    Ok(json!({"op":op, "path":path}))
}

// Explorer can pass a model as the first argument without a project window.
pub(crate) fn standalone(path: &Path) -> io::Result<Command> {
    let model = std::path::absolute(path)?;
    let project = model
        .ancestors()
        .skip(1)
        .find(|folder| {
            folder
                .file_name()
                .is_some_and(|name| name.eq_ignore_ascii_case("Assets"))
        })
        .and_then(Path::parent)
        .filter(|root| hub::project_file(root).is_ok())
        .unwrap_or(Path::new(""));
    if !supported(&model) || !model.is_file() {
        return Err(io::Error::other("请检查模型文件和格式。"));
    }
    let mut command = viewport::bridge()?;
    command.arg("--model-studio").arg(project).arg(model);
    Ok(command)
}

fn notice(project: &Path, line: &str) -> Option<Result<Notice, String>> {
    if line == "saved" || line.starts_with("created:") {
        return Some(Ok(Notice::Saved));
    }
    if line == "rigSettings" {
        return Some(Ok(Notice::RigSettings));
    }
    // A Rig window may have changed targets internally since it was opened.
    let (path, first_added) = if let Some(result) = line.strip_prefix("rigResult:") {
        let (count, file) = result.split_once(':')?;
        (PathBuf::from(file), Some(count.parse().ok()?))
    } else {
        (PathBuf::from(line.strip_prefix("rigSaved:")?), None)
    };
    Some(
        if path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("glb"))
            && is_project_asset(project, &path)
        {
            Ok(Notice::RigSaved(path, first_added))
        } else {
            Err("生成的模型路径无效，请检查项目 Assets 中的 GLB 文件。".into())
        },
    )
}

impl Studio {
    pub(super) fn model_notice(&mut self, line: &str) {
        match notice(&self.doc.project_root, line) {
            Some(Err(message)) => self.error(message),
            Some(Ok(Notice::RigSaved(path, first_added))) => {
                self.reveal_rig_result(path, first_added)
            }
            Some(Ok(Notice::RigSettings)) => {
                self.session.models.changed(&[]);
                self.log("已保存 Rig 配置。");
            }
            Some(Ok(Notice::Saved)) if !self.session.assets.embedded => {
                self.session.thumbnails.changed(&[]);
                self.session.models.changed(&[]);
                self.refresh_assets();
                self.log("模型已保存，内容浏览器已刷新。");
            }
            _ => {}
        }
    }
    pub(crate) fn open_model_studio(&mut self, model: Option<&Path>, cx: &mut Context<Self>) {
        self.open_workbench(model, Workbench::Model, cx);
    }

    pub(crate) fn open_model_rig(&mut self, path: &Path, cx: &mut Context<Self>) {
        if self.session.playing
            || self.session.models.saving
            || self.selected_file().is_none_or(|file| file.path != path)
        {
            return;
        }
        self.session.models.pause();
        self.open_workbench(Some(path), Workbench::Rig, cx);
    }

    fn open_workbench(&mut self, model: Option<&Path>, mode: Workbench, cx: &mut Context<Self>) {
        if let Err(error) = request(&self.doc.project_root, model, mode)
            .and_then(|job| self.send_to_models(job, cx))
        {
            self.error(format!("无法打开工作台，{error}"));
        } else if mode == Workbench::Rig {
            self.log("正在打开 Rig 配置和动作复用。");
        } else if let Some(model) = model {
            self.log(format!("正在模型工作台中打开 {}", model.display()));
        } else {
            self.log("已打开模型工作台。将 GLB 保存到 Assets 后，可从内容浏览器拖入关卡。");
        }
    }
    fn reveal_rig_result(&mut self, path: PathBuf, first_added: Option<usize>) {
        self.viewport
            .post(json!({"op":"indexModelClip","root":self.doc.project_root,"path":path}));
        self.session.thumbnails.changed(std::slice::from_ref(&path));
        self.session.models.changed(std::slice::from_ref(&path));
        self.log(format!("已生成带动作的模型   {}", path.display()));
        // A detached workbench can finish while a different editor is active.
        // Don't discard an unfinished rename, scene edit or world-tool draft.
        if self.loading
            || self.session.playing
            || self.session.busy
            || self.session.text.is_some()
            || self.entry.is_some()
            || self.session.world.mode.is_some()
            || self.session.assets.pending.is_some()
        {
            if !self.session.assets.embedded && self.session.assets.filter.is_empty() {
                self.refresh_assets();
            }
            return;
        }
        self.dismiss_media();
        self.display_bottom(false);
        self.follow_shortcut(path.clone());
        if let Some(file) = self.session.selected_asset
            && self.selected_file().is_some_and(|entry| entry.path == path)
        {
            self.session.assets.toggle_model(file);
            if let Some(index) = first_added {
                self.session.models.show_animation(path, index);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn standalone_and_project_models_launch_the_same_workbench() {
        let root = std::env::temp_dir().join(format!("cuiguang-fbx-{}", std::process::id()));
        let folder = root.join("Assets").join("角色 模型");
        std::fs::create_dir(&root).unwrap();
        std::fs::create_dir_all(&folder).unwrap();
        std::fs::write(
            root.join("测试.cgproject"),
            r#"{"Name":"测试","Version":1}"#,
        )
        .unwrap();
        for ext in ["FbX", "OBJ", "GlB", "glTF", "CgModel"] {
            let model = folder.join(format!("小鹿 01.{ext}"));
            std::fs::write(&model, []).unwrap();
            let cmd = standalone(&model).unwrap();
            let args = cmd.get_args().collect::<Vec<_>>();
            let args = &args[args.len() - 3..];
            assert_eq!(args[0], "--model-studio");
            assert_eq!(Path::new(args[1]), root);
            assert_eq!(Path::new(args[2]), model);
            assert_eq!(
                request(&root, Some(&model), Workbench::Model).unwrap(),
                json!({"op":"model","path":model})
            );
            let rig = request(&root, Some(&model), Workbench::Rig);
            assert!(renderable(&model));
            if ext == "OBJ" {
                assert!(rig.is_err());
            } else {
                assert_eq!(rig.unwrap(), json!({"op":"rig","path":model}));
            }
        }
        assert_eq!(
            request(&root, None, Workbench::Model).unwrap(),
            json!({"op":"model","path":null})
        );
        assert!(request(&root, Some(&root.join("测试.cgproject")), Workbench::Model).is_err());
        assert!(request(&root, None, Workbench::Rig).is_err());
        std::fs::remove_dir_all(&root).unwrap();
    }

    #[test]
    fn rig_notices_only_reveal_generated_models_inside_project_assets() {
        let root = std::env::temp_dir().join(format!("cuiguang-rig-notice-{}", std::process::id()));
        let folder = root.join("Assets").join("角色 模型");
        std::fs::create_dir(&root).unwrap();
        std::fs::create_dir_all(&folder).unwrap();
        let model = folder.join("小鹿 奔跑.GLB");
        let other = root.join("AssetsOther").join("outside.glb");
        let config = folder.join("骨架.json");
        std::fs::create_dir(other.parent().unwrap()).unwrap();
        for file in [&model, &other, &config] {
            std::fs::write(file, []).unwrap();
        }
        let read = |path: &Path| notice(&root, &format!("rigSaved:{}", path.display()));
        assert_eq!(
            read(&model),
            Some(Ok(Notice::RigSaved(model.clone(), None)))
        );
        assert_eq!(
            notice(&root, &format!("rigResult:4:{}", model.display())),
            Some(Ok(Notice::RigSaved(model.clone(), Some(4))))
        );
        assert_eq!(notice(&root, "rigSettings"), Some(Ok(Notice::RigSettings)));
        assert_eq!(notice(&root, "saved"), Some(Ok(Notice::Saved)));
        assert!(notice(&root, "progress").is_none());
        for bad in [
            other,
            config,
            folder.join("missing.glb"),
            folder.join("../../AssetsOther/outside.glb"),
            folder.join("../角色 模型/小鹿 奔跑.GLB"),
            PathBuf::from("Assets/角色 模型/小鹿 奔跑.GLB"),
        ] {
            assert!(matches!(read(&bad), Some(Err(_))), "{}", bad.display());
        }
        std::fs::remove_dir_all(&root).unwrap();
    }
}
