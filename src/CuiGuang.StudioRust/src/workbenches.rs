use super::*;
use std::{
    io::{self, BufRead, BufReader, Write},
    path::Path,
    process::{Command, Stdio},
    thread,
};

#[derive(Default)]
pub(crate) struct Workbenches {
    models: Option<Host>,
    assets: Option<Host>,
}

#[derive(Clone, Copy)]
enum Kind {
    Models,
    Assets,
}

// The Studio owns the only sender. Dropping a host cancels delivery of stale
// events and closes stdin, even if the Hub or another project is still open.
struct Host {
    project: PathBuf,
    jobs: async_channel::Sender<Value>,
    _events: gpui::Task<()>,
}

impl Host {
    fn start(project: &Path, kind: Kind, mut command: Command, cx: &mut Context<Studio>) -> Self {
        let (jobs, requests) = async_channel::bounded::<Value>(32);
        let (send, events) = async_channel::unbounded::<String>();
        // Neither process creation nor pipe back-pressure belongs on the GPUI thread.
        thread::spawn(move || {
            let mut child = match command.stdin(Stdio::piped()).stdout(Stdio::piped()).spawn() {
                Ok(child) => child,
                Err(error) => {
                    let _ = send.send_blocking(format!("error:{error}"));
                    return;
                }
            };
            let pid = child.id();
            let mut input = child.stdin.take().unwrap();
            let output = child.stdout.take().unwrap();
            let reader = requests.clone();
            thread::spawn(move || {
                while let Ok(job) = reader.recv_blocking() {
                    // A prestarted process needs foreground permission again on
                    // every user-initiated activation, including after Hide().
                    unsafe { AllowSetForegroundWindow(pid) };
                    if writeln!(input, "{job}").is_err() {
                        reader.close();
                        break;
                    }
                }
            });
            for line in BufReader::new(output).lines().map_while(Result::ok) {
                if line == "detached" {
                    requests.close();
                }
                if send.send_blocking(line).is_err() || requests.is_closed() {
                    break;
                }
            }
            requests.close();
            if !child.wait().is_ok_and(|status| status.success()) {
                let _ = send.send_blocking("error:工作台异常退出，请重新打开。".into());
            }
        });
        let task = cx.spawn(async move |this, cx| {
            while let Ok(line) = events.recv().await {
                if this
                    .update(cx, |studio, cx| {
                        if let Some(message) = line.strip_prefix("error:") {
                            studio.error(message);
                        } else {
                            match kind {
                                Kind::Models => studio.model_notice(&line),
                                Kind::Assets => studio.asset_notice(&line, cx),
                            }
                        }
                        cx.notify();
                    })
                    .is_err()
                {
                    break;
                }
            }
        });
        Self {
            project: project.into(),
            jobs,
            _events: task,
        }
    }

    fn get<'a>(
        slot: &'a mut Option<Self>,
        project: &Path,
        kind: Kind,
        command: impl FnOnce() -> io::Result<Command>,
        cx: &mut Context<Studio>,
    ) -> io::Result<&'a Self> {
        if slot
            .as_ref()
            .is_none_or(|host| host.project != project || host.jobs.is_closed())
        {
            *slot = None;
            *slot = Some(Self::start(project, kind, command()?, cx));
        }
        Ok(slot.as_ref().unwrap())
    }

    fn post(&self, job: Value) -> io::Result<()> {
        self.jobs
            .try_send(job)
            .map_err(|_| io::Error::other("工作台忙碌或已退出，请稍后重试。"))
    }
}

impl Studio {
    fn models_host(&mut self, cx: &mut Context<Self>) -> io::Result<&Host> {
        let root = &self.doc.project_root;
        Host::get(
            &mut self.workbenches.models,
            root,
            Kind::Models,
            || {
                let mut command = viewport::bridge()?;
                command.arg("--model-host").arg(root);
                Ok(command)
            },
            cx,
        )
    }

    fn assets_host(&mut self, cx: &mut Context<Self>) -> io::Result<&Host> {
        let Some(editor) = &self.classic else {
            return Err(io::Error::other(
                "未找到资源编辑器，请检查安装目录中的 classic 文件夹。",
            ));
        };
        let manifest = if self.doc.project_file.is_file() {
            self.doc.project_file.clone()
        } else if !self.doc.project_root.as_os_str().is_empty()
            && let Ok(file) = hub::project_file(&self.doc.project_root)
        {
            file
        } else {
            self.workbenches.assets = None;
            return Err(io::Error::other("请先打开该资源所属的项目。"));
        };
        Host::get(
            &mut self.workbenches.assets,
            &manifest,
            Kind::Assets,
            || editor.asset_host(&manifest),
            cx,
        )
    }

    pub(super) fn prepare_workbenches(&mut self, cx: &mut Context<Self>) {
        if self.check.is_some() || self.benchmark.is_some() {
            return;
        }
        // Resolve the actual project only after a successful load/save-as.
        // Missing optional editors get a diagnostic on the first explicit open.
        let _ = self.models_host(cx);
        let _ = self.assets_host(cx);
    }

    pub(super) fn send_to_assets(&mut self, job: Value, cx: &mut Context<Self>) -> io::Result<()> {
        self.assets_host(cx)?.post(job)
    }

    pub(super) fn send_to_models(&mut self, job: Value, cx: &mut Context<Self>) -> io::Result<()> {
        self.models_host(cx)?.post(job)
    }

    fn asset_notice(&mut self, line: &str, cx: &mut Context<Self>) {
        if let Some(path) = line.strip_prefix("openModel:") {
            self.open_model_studio(Some(Path::new(path)), cx);
        } else if let Some(path) = line.strip_prefix("createFbx:") {
            if let Err(error) = self.send_to_models(json!({"op":"create","path":path}), cx) {
                self.error(error.to_string());
            }
        } else if line == "detached" {
            // The user switched projects inside the resource editor.
            let _ = self.assets_host(cx);
        }
    }
}
