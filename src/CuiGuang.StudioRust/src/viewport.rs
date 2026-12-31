use gpui::{Bounds, Pixels, Window};
use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use serde_json::{Value, json};
use std::{
    cell::{Cell, RefCell},
    io::{self, BufRead, BufReader, Write},
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::{Command, Stdio},
    ptr::null_mut,
    rc::Rc,
    sync::mpsc,
    thread,
};
use windows_sys::Win32::{
    Foundation::HWND, System::LibraryLoader::GetModuleHandleW, UI::WindowsAndMessaging::*,
};

pub fn native_id(window: &Window) -> HWND {
    match HasWindowHandle::window_handle(window).unwrap().as_raw() {
        RawWindowHandle::Win32(handle) => handle.hwnd.get() as HWND,
        _ => unreachable!(),
    }
}

/// Win32 owns the child lifetime. Disabling child input leaves picking and
/// mouse gestures in the GPUI event tree instead of the render process.
#[derive(Clone)]
pub struct Viewport {
    handle: HWND,
    placement: Rc<Cell<Placement>>,
    preview: Rc<RefCell<Option<(PathBuf, [i32; 4])>>>,
    pub bounds: Rc<Cell<Bounds<Pixels>>>,
    sender: mpsc::Sender<Value>,
}

fn physical_rect(bounds: Bounds<Pixels>, scale: f32) -> [i32; 4] {
    [
        bounds.origin.x,
        bounds.origin.y,
        bounds.size.width,
        bounds.size.height,
    ]
    .map(|n| (f32::from(n) * scale).round() as i32)
}

#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
struct Placement {
    rect: [i32; 4],
    visible: bool,
}

impl Placement {
    fn new(rect: [i32; 4], ready: bool) -> Self {
        Self {
            rect,
            visible: ready && rect[2] > 0 && rect[3] > 0,
        }
    }

    fn accepts(self, width: i64, height: i64) -> bool {
        let [_, _, w, h] = self.rect;
        w > 0 && h > 0 && width == i64::from(w.min(16384)) && height == i64::from(h.min(16384))
    }
}

pub(crate) fn bridge() -> io::Result<Command> {
    let packaged = std::env::current_exe()?
        .with_file_name("bridge")
        .join("CuiGuang.StudioBridge.exe");
    let mut command =
        if packaged.is_file() {
            Command::new(packaged)
        } else {
            let mut command = Command::new("dotnet");
            command.arg(PathBuf::from(env!("CARGO_MANIFEST_DIR")).join(
                "../CuiGuang.StudioBridge/bin/Release/net8.0-windows/CuiGuang.StudioBridge.dll",
            ));
            command
        };
    command.creation_flags(0x08000000);
    Ok(command)
}

impl Viewport {
    pub fn open(window: &Window) -> io::Result<(Self, async_channel::Receiver<Value>)> {
        let parent = native_id(window);
        // SAFETY: executed on the parent window thread. STATIC is a built-in
        // window class and lpParam is unused. The parent owns the new HWND.
        let handle = unsafe {
            let style = GetWindowLongW(parent, GWL_STYLE);
            SetWindowLongW(parent, GWL_STYLE, style | WS_CLIPCHILDREN as i32);
            CreateWindowExW(
                WS_EX_NOACTIVATE,
                windows_sys::w!("STATIC"),
                null_mut(),
                WS_CHILD | WS_DISABLED | WS_CLIPSIBLINGS,
                0,
                0,
                1,
                1,
                parent,
                null_mut(),
                GetModuleHandleW(null_mut()),
                null_mut(),
            )
        };
        if handle.is_null() {
            return Err(io::Error::last_os_error());
        }
        // The input regression test requests a trace of presented camera poses.
        // No per-frame IPC in normal use, and never overwrite an existing file.
        let mut trace = std::env::var_os("CUIGUANG_FLIGHT_TRACE")
            .and_then(|path| std::fs::File::create_new(path).ok());
        let mut command = bridge()?;
        command.arg("--viewport").arg((handle as isize).to_string());
        if trace.is_some() {
            command.arg("--check-flight");
        }
        let mut child = command
            .stdout(Stdio::piped())
            .stdin(Stdio::piped())
            .spawn()?;
        let mut input = child.stdin.take().unwrap();
        let output = child.stdout.take().unwrap();
        let (send, receive) = mpsc::channel::<Value>();
        let (events, messages) = async_channel::unbounded::<Value>();
        // Never block the window thread on a render call (DXGI may itself
        // synchronously send a message to the HWND during resize/present).
        thread::spawn(move || {
            for command in receive {
                if writeln!(input, "{command}").is_err() {
                    break;
                }
            }
        });
        thread::spawn(move || {
            for line in BufReader::new(output).lines().map_while(Result::ok) {
                if let Ok(event) = serde_json::from_str::<Value>(&line) {
                    if let Some(file) = &mut trace
                        && event["kind"] == "flightFrame"
                    {
                        let _ = writeln!(file, "{line}");
                    } else if events.send_blocking(event).is_err() {
                        break;
                    }
                }
            }
            let _ = child.wait();
            let _ = events.send_blocking(json!({"kind":"disconnected"}));
        });
        Ok((
            Self {
                handle,
                sender: send,
                placement: Rc::default(),
                preview: Rc::default(),
                bounds: Rc::default(),
            },
            messages,
        ))
    }

    pub fn post(&self, command: Value) {
        let _ = self.sender.send(command);
    }

    pub fn matches_frame(&self, width: i64, height: i64) -> bool {
        self.placement.get().accepts(width, height)
    }

    // The bridge owns playback and its clock. Only selection and layout
    // changes cross the pipe, even when the scene is rendering continuously.
    pub fn arrange_preview(&self, path: &Path, bounds: Bounds<Pixels>, scale: f32) {
        let rect = physical_rect(bounds, scale);
        let [x, y, width, height] = rect;
        if width <= 0 || height <= 0 {
            return self.hide_preview();
        }
        let mut current = self.preview.borrow_mut();
        if current
            .as_ref()
            .is_some_and(|(file, r)| file == path && *r == rect)
        {
            return;
        }
        *current = Some((path.to_owned(), rect));
        self.post(
            json!({"op":"mediaPreview", "path":path, "x":x, "y":y, "width":width, "height":height}),
        );
    }

    pub fn hide_preview(&self) {
        if self.preview.take().is_some() {
            self.post(json!({"op":"mediaPreview"}));
        }
    }

    pub fn arrange(&self, bounds: Bounds<Pixels>, scale: f32, ready: bool) {
        self.bounds.set(bounds);
        let [x, y, w, h] = physical_rect(bounds, scale);
        // Allocate the real swap-chain size immediately, but keep the child
        // hidden until it owns a complete frame. WS_CLIPCHILDREN would otherwise
        // punch an unpainted hole through the editor during renderer startup.
        let next = Placement::new([x, y, w, h], ready);
        let old = self.placement.replace(next);
        if old != next {
            let visibility = if next.visible {
                SWP_SHOWWINDOW
            } else {
                SWP_HIDEWINDOW
            };
            // SAFETY: GPUI arranges the child on its owning UI thread.
            unsafe {
                SetWindowPos(
                    self.handle,
                    HWND_TOP,
                    x,
                    y,
                    w,
                    h,
                    SWP_NOACTIVATE | visibility,
                );
            }
            if old.rect[2..] != next.rect[2..] {
                self.post(json!({"op":"size", "width":w, "height":h}));
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn showing_the_first_frame_does_not_require_a_resize() {
        let rect = [240, 99, 970, 550];
        let waiting = Placement::new(rect, false);
        assert!(!waiting.visible);
        assert!(waiting.accepts(970, 550));
        assert!(!waiting.accepts(960, 550));
        let ready = Placement::new(rect, true);
        assert_ne!(waiting, ready);
        assert!(ready.visible);
        for rect in [[0, 0, 0, 0], [6, 7, 100, 0], [1, 1, 0, 10]] {
            let empty = Placement::new(rect, true);
            assert!(!empty.visible);
            assert!(!empty.accepts(rect[2].into(), rect[3].into()));
        }
    }
}
