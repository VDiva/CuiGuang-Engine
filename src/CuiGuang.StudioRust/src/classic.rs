use std::{
    io,
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::Command,
};

pub enum Editor {
    Packaged(PathBuf),
    Source(PathBuf),
}

impl Editor {
    pub fn detect() -> Option<Self> {
        let binary = std::env::current_exe().ok()?;
        let classic = binary.with_file_name("classic").join("CuiGuang.Editor.exe");
        if classic.is_file() {
            return Some(Self::Packaged(classic));
        }

        // Only source builds may resolve a local project. Moving a distribution
        // must never cause it to execute a project found in the current directory.
        let source = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
        if !binary.starts_with(source.join("target")) {
            return None;
        }
        let project = source
            .parent()?
            .join("CuiGuang.Editor/CuiGuang.Editor.csproj");
        project.is_file().then_some(Self::Source(project))
    }

    fn command(&self, path: &Path) -> io::Result<Command> {
        let mut command = match self {
            Self::Packaged(binary) => Command::new(binary),
            Self::Source(project) => {
                let sdk = std::env::var_os("DOTNET_ROOT")
                    .map(|root| PathBuf::from(root).join("dotnet.exe"))
                    .filter(|sdk| sdk.is_file())
                    .unwrap_or_else(|| PathBuf::from("dotnet"));
                let mut command = Command::new(sdk);
                let dll = project
                    .with_file_name("bin")
                    .join("Release/net8.0-windows/CuiGuang.Editor.dll");
                if dll.is_file() {
                    command.arg(dll);
                } else {
                    command
                        .args(["run", "--project"])
                        .arg(project)
                        .args(["-c", "Release", "--"]);
                }
                command
            }
        };
        if !path.as_os_str().is_empty() {
            if !path.is_file() {
                return Err(io::Error::new(
                    io::ErrorKind::NotFound,
                    "场景文件已移走，请先保存副本。",
                ));
            }
            // Keep the scene as one OS argument, including spaces, Unicode and shell metacharacters.
            command.arg(std::path::absolute(path)?);
        }
        command.creation_flags(0x08000000);
        Ok(command)
    }

    fn for_document(
        &self,
        path: &Path,
        project: Option<&Path>,
        framework: bool,
    ) -> io::Result<Command> {
        let mut cmd = self.command(project.unwrap_or(path))?;
        if project.is_some() && !path.as_os_str().is_empty() {
            if !path.is_file() {
                return Err(io::Error::new(
                    io::ErrorKind::NotFound,
                    "找不到当前场景，请先保存副本。",
                ));
            }
            cmd.arg(std::path::absolute(path)?);
        }
        if framework {
            cmd.arg("--framework");
        }
        Ok(cmd)
    }

    pub fn open(&self, path: &Path, project: Option<&Path>, framework: bool) -> io::Result<()> {
        self.for_document(path, project, framework)?.spawn()?;
        Ok(())
    }

    fn for_asset(&self, project: &Path, asset: &Path) -> io::Result<Command> {
        if !project.is_file() || !asset.is_file() {
            return Err(io::Error::new(
                io::ErrorKind::NotFound,
                "项目或资源已移走。",
            ));
        }
        let mut cmd = self.command(project)?;
        cmd.arg("--edit-asset").arg(std::path::absolute(asset)?);
        Ok(cmd)
    }

    pub fn edit_asset(&self, project: &Path, asset: &Path) -> io::Result<()> {
        self.for_asset(project, asset)?.spawn()?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn editor_receives_one_absolute_scene_argument() {
        let path = std::env::temp_dir().join(format!("淬光 & copy % {}.cgs", std::process::id()));
        let file = std::fs::File::create_new(&path).unwrap();
        drop(file);
        let editor = Editor::Packaged("CuiGuang.Editor.exe".into());
        let command = editor.command(&path).unwrap();
        let manifest = path.with_extension("cgproject");
        drop(std::fs::File::create_new(&manifest).unwrap());
        let both = editor.for_document(&path, Some(&manifest), true).unwrap();
        let edit = editor.for_asset(&manifest, &path).unwrap();
        assert_eq!(
            edit.get_args().collect::<Vec<_>>(),
            vec![
                manifest.as_os_str(),
                std::ffi::OsStr::new("--edit-asset"),
                path.as_os_str()
            ]
        );
        assert_eq!(
            both.get_args().collect::<Vec<_>>(),
            vec![
                manifest.as_os_str(),
                path.as_os_str(),
                std::ffi::OsStr::new("--framework")
            ]
        );
        std::fs::remove_file(&manifest).unwrap();
        std::fs::remove_file(&path).unwrap();
        assert_eq!(
            command.get_args().collect::<Vec<_>>(),
            vec![path.as_os_str()]
        );
        assert!(editor.command(&path).is_err());
        assert!(editor.for_asset(&manifest, &path).is_err());
        assert_eq!(editor.command(Path::new("")).unwrap().get_args().count(), 0);
    }
}
