use super::*;
use std::{
    io::{self, BufRead, BufReader},
    path::Path,
    process::{Command, Stdio},
};

pub(crate) fn supported(path: &Path) -> bool {
    path.extension()
        .and_then(|ext| ext.to_str())
        .is_some_and(|ext| {
            matches!(
                ext.to_ascii_lowercase().as_str(),
                "glb" | "gltf" | "obj" | "fbx"
            )
        })
}

fn command(project: &Path, model: Option<&Path>) -> io::Result<Command> {
    let mut command = viewport::bridge()?;
    command.arg("--model-studio").arg(project);
    if let Some(path) = model {
        if !supported(path) || !path.is_file() {
            return Err(io::Error::other("请检查模型文件和格式。"));
        }
        command.arg(std::path::absolute(path)?);
    }
    Ok(command)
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
    command(project, Some(&model))
}

// An independent workbench can stay open across scene changes. Only its save
// notification comes back to Studio. It never borrows the live viewport.
fn launch(
    project: &Path,
    model: Option<&Path>,
) -> io::Result<async_channel::Receiver<Result<(), String>>> {
    let mut child = command(project, model)?
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .spawn()?;
    let output = child.stdout.take().unwrap();
    let (send, receive) = async_channel::unbounded();
    std::thread::spawn(move || {
        for line in BufReader::new(output).lines().map_while(Result::ok) {
            if line == "saved" {
                let _ = send.send_blocking(Ok(()));
            }
        }
        if !child.wait().is_ok_and(|status| status.success()) {
            let _ = send.send_blocking(Err("模型工作台异常退出。".into()));
        }
    });
    Ok(receive)
}

impl Studio {
    pub(crate) fn open_model_studio(&mut self, model: Option<&Path>, cx: &mut Context<Self>) {
        let project = self.doc.project_root.clone();
        let events = match launch(&project, model) {
            Ok(events) => events,
            Err(error) => {
                self.error(format!("无法启动模型工作台，{error}"));
                return;
            }
        };
        if let Some(model) = model {
            self.log(format!("正在模型工作台中打开 {}", model.display()));
        } else {
            self.log("已启动模型工作台。将 GLB 保存到 Assets 后，可从内容浏览器拖入关卡。");
        }
        cx.spawn(async move |this, cx| {
            while let Ok(event) = events.recv().await {
                if this
                    .update(cx, |studio, cx| {
                        if studio.doc.project_root != project {
                            return;
                        }
                        if let Err(message) = event {
                            studio.error(message);
                        } else if !studio.session.assets.embedded {
                            studio.session.thumbnails.changed(&[]);
                            studio.refresh_assets();
                            studio.log("模型已保存，内容浏览器已刷新。");
                        }
                        cx.notify();
                    })
                    .is_err()
                {
                    break;
                }
            }
        })
        .detach();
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
        for ext in ["FbX", "OBJ", "GlB", "glTF"] {
            let model = folder.join(format!("小鹿 01.{ext}"));
            std::fs::write(&model, []).unwrap();
            for cmd in [
                standalone(&model).unwrap(),
                command(&root, Some(&model)).unwrap(),
            ] {
                let args = cmd.get_args().collect::<Vec<_>>();
                let request = &args[args.len() - 3..];
                assert_eq!(request[0], "--model-studio");
                assert_eq!(Path::new(request[1]), root);
                assert_eq!(Path::new(request[2]), model);
            }
        }
        assert!(command(&root, Some(&root.join("测试.cgproject"))).is_err());
        std::fs::remove_dir_all(&root).unwrap();
    }
}
