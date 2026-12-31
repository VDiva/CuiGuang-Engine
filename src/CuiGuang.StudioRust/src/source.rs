use super::*;
use std::path::Path;

// The bridge has the current project root, the C# compiler and the exact engine DLL
// used by this editor. It prepares the workspace before starting the user's IDE.
fn script_request(path: &Path, line: usize) -> Value {
    json!({"op":"openScript","path":path,"line":line.max(1)})
}

impl Studio {
    pub fn open_script(&mut self, path: &Path, line: usize) {
        if self.loading || self.saving || self.session.busy {
            return;
        }
        self.request(script_request(path, line));
    }

    pub fn script_editor_result(&mut self, message: &Value) {
        self.finish_busy(message["reqId"].as_u64());
        let text = message["message"].as_str().unwrap_or_default();
        if message["ok"] == true {
            self.log(text);
        } else {
            if let Some(path) = message["path"].as_str() {
                let line = message["line"].as_u64().unwrap_or(1) as usize;
                self.display_bottom(true);
                self.show_source(PathBuf::from(path), line);
            }
            self.error(format!("未能打开 C# 工程，{text}"));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn script_path_and_diagnostic_line_are_separate() {
        let path = Path::new(r"C:\游戏 & Demo\Assets\100% 我的脚本.cs");
        let data = script_request(path, 7);
        assert_eq!(data["op"], "openScript");
        assert_eq!(data["path"], path.to_str().unwrap());
        assert_eq!(data["line"], 7);
        assert_eq!(script_request(path, 0)["line"], 1);
    }
}
