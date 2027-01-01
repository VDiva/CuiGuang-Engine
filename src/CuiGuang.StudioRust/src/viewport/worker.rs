use super::*;
use std::process::{Child, ChildStdin, ChildStdout};

// Asset workers have a dedicated pipe, independent of scene input and rendering.
pub(crate) struct Worker {
    child: Child,
    input: ChildStdin,
    pub output: BufReader<ChildStdout>,
}

impl Worker {
    pub fn open(mode: &str) -> io::Result<Self> {
        let mut child = bridge()?
            .arg(mode)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()?;
        Ok(Self {
            input: child.stdin.take().unwrap(),
            output: BufReader::new(child.stdout.take().unwrap()),
            child,
        })
    }

    pub fn request(&mut self, job: &Value) -> io::Result<Value> {
        writeln!(self.input, "{job}")?;
        self.input.flush()?;
        let mut line = String::new();
        self.output.read_line(&mut line)?;
        Ok(serde_json::from_str(&line)?)
    }
}

impl Drop for Worker {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}
