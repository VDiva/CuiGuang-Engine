//! Project overview and read-only Git integration. Run all disk work off the UI thread.
use std::{path::{Path, PathBuf}, process::{Command, Stdio}, os::windows::process::CommandExt, io::Read};

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Panel { Compare, Trace, Scenes, Changes }

impl Panel {
    pub fn title(self) -> &'static str {
        match self {
            Self::Compare => "属性对照",
            Self::Trace => "日志与帧详情",
            Self::Scenes => "项目场景",
            Self::Changes => "版本控制 · Git",
        }
    }
}

pub fn scene_files(root: &Path) -> Result<Vec<PathBuf>, String> {
    if root.as_os_str().is_empty() { return Err("请先打开项目。".into()); }
    let mut dirs = vec![root.join("Assets")];
    let mut scenes = Vec::new();
    while let Some(dir) = dirs.pop() {
        for entry in std::fs::read_dir(dir).map_err(|e|e.to_string())? {
            let file = entry.map_err(|e|e.to_string())?;
            let kind = file.file_type().map_err(|e|e.to_string())?;
            if kind.is_dir() { dirs.push(file.path()); }
            else if kind.is_file() && file.path().extension().is_some_and(|e| e.eq_ignore_ascii_case("cgs")) {
                scenes.push(file.path());
            }
        }
    }
    scenes.sort();
    Ok(scenes)
}

#[derive(Clone,Debug)]
pub struct Change {
    pub state: String,
    pub path: PathBuf,
}
impl Change {
    pub fn conflict(&self) -> bool {
        self.state.contains('U') || matches!(self.state.as_str(), "AA" | "DD")
    }
    pub fn label(&self) -> &'static str {
        if self.conflict() {return "冲突";}
        if self.state == "??" {return "未跟踪";}
        if self.state.contains('D') {return "删除";}
        if self.state.contains('A') {return "新增";}
        if self.state.ends_with(' ') {return "已暂存";}
        "修改"
    }
}

fn parse_status(project: &Path, repo: &Path, bytes: &[u8]) -> Vec<Change> {
    let mut entries = Vec::new();
    // --no-renames guarantees one NUL-delimited path for every status pair.
    for record in bytes.split(|b| *b == 0).filter(|r|r.len()>3 && r[2]==b' ') {
        let Ok(name) = std::str::from_utf8(&record[3..]) else {continue};
        let path = repo.join(name);
        if !path.starts_with(project) || Path::new(name).components().any(|c| !matches!(c, std::path::Component::Normal(_))) {continue;}
        entries.push(Change{state: String::from_utf8_lossy(&record[..2]).to_string(),path});
    }
    entries.sort_by_key(|c| !c.conflict());
    entries
}

fn git(project: &Path, args: &[&str], path: &Path, limit: u64) -> Result<Vec<u8>,String> {
    let mut job = Command::new("git");
    job.arg("-C").arg(project).args(["--no-pager","--no-optional-locks","--literal-pathspecs","-c","core.fsmonitor=false",
        "-c","core.quotePath=false"]).args(args);
    if !path.as_os_str().is_empty() { job.arg("--").arg(path); }
    let mut child=job.creation_flags(0x08000000).stdin(Stdio::null()).stdout(Stdio::piped())
        .stderr(Stdio::null()).spawn().map_err(|_|"无法启动 Git，请检查 Git 是否在 PATH 中。".to_string())?;
    let mut data = Vec::new();
    let output=child.stdout.take().unwrap().take(limit+1).read_to_end(&mut data);
    if data.len() as u64 > limit || output.is_err() {let _=child.kill();}
    let exit=child.wait().map_err(|e|e.to_string())?;
    if data.len() as u64 > limit {return Err("结果过大，请在本地 Git 客户端查看。".into());}
    if !exit.success() {return Err("无法读取 Git 数据，请确认项目在本机可用的 Git 工作树中。".into());}
    output.map_err(|e|e.to_string())?;
    Ok(data)
}

pub fn status(project: &Path) -> Result<Vec<Change>,String> {
    if project.as_os_str().is_empty() {return Err("请先打开项目。".into());}
    let top=git(project, &["rev-parse","--show-toplevel"], Path::new(""), 32768)?;
    let repo=PathBuf::from(String::from_utf8_lossy(&top).trim_end());
    let bytes=git(project,&["status","--porcelain=v1","--no-renames","-z","--untracked-files=normal"],Path::new("."),4_194_304)?;
    Ok(parse_status(project,&repo,&bytes))
}

pub fn inspect(root:&Path, change:&Change, history:bool)->Result<String,String>{
    let path=change.path.strip_prefix(root).map_err(|e| e.to_string())?;
    if change.state=="??" {return Ok("未跟踪的文件或目录没有历史版本。使用「定位」查看本地内容。".into())}
    let args = if history {
        &["log","-n","30","--format=%h  %cs  %an  %s"][..]
    } else {
        &["diff","--no-color","--no-ext-diff","--no-textconv","--no-renames","HEAD"][..]
    };
    let data=git(root,args,path,512*1024)?;
    if data.is_empty() {return Ok("没有可显示的内容。".into());}
    Ok(String::from_utf8_lossy(&data).into_owned())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn status_keeps_paths_and_sorts_conflicts() {
        let files=parse_status(Path::new("C:/repo/游戏"),Path::new("C:/repo"),
            " M 游戏/Assets/a b.prefab\0?? 游戏/新 场景.cgs\0UU 游戏/角色.cs\0DD other/file\0A  游戏/../other\0".as_bytes());
        assert_eq!(files.len(),3);
        assert!(files[0].conflict());
        assert!(files[1].path.ends_with("a b.prefab"));
        assert_eq!(files[2].label(),"未跟踪");
    }
}
