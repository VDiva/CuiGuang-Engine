use gpui::{Bounds, Pixels, Window};
mod companions;
mod worker;
pub(crate) use worker::Worker;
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
    Foundation::HWND,
    Graphics::Gdi::{
        CombineRgn, CreateRectRgn, CreateRoundRectRgn, DeleteObject, RGN_DIFF, SetWindowRgn,
    },
    System::LibraryLoader::GetModuleHandleW,
    UI::WindowsAndMessaging::*,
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
    panes: Rc<RefCell<[companions::Pane; 3]>>,
    placement: Rc<Cell<Placement>>,
    clip: Rc<Cell<Option<ViewportClip>>>,
    preview: Rc<RefCell<Option<(PathBuf, [i32; 4])>>>,
    pub bounds: Rc<Cell<Bounds<Pixels>>>,
    sender: Rc<RefCell<mpsc::Sender<Value>>>,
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

#[derive(Clone, Copy, PartialEq, Eq)]
struct ViewportClip {
    size: [i32; 2],
    holes: [[i32; 4]; 2],
    corner: i32,
}

impl ViewportClip {
    fn measure(rect: [i32; 4], controls: [Bounds<Pixels>; 2], scale: f32) -> Option<Self> {
        let [x, y, w, h] = rect;
        let holes = controls.map(|b| {
            let [left, top, width, height] = physical_rect(b, scale);
            [left - x, top - y, left - x + width, top - y + height]
        });
        (w > 0 && h > 0 && holes.iter().all(|r| r[2] > r[0] && r[3] > r[1])).then_some(Self {
            size: [w, h],
            holes,
            corner: (10. * scale).round() as i32,
        })
    }
}

#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
struct Placement {
    rect: [i32; 4],
    render: [i32; 2],
    safe: bool,
    visible: bool,
}

impl Placement {
    fn new(rect: [i32; 4], ready: bool) -> Self {
        Self {
            rect,
            render: [rect[2], rect[3]],
            safe: false,
            visible: ready && rect[2] > 0 && rect[3] > 0,
        }
    }

    fn accepts(self, width: i64, height: i64) -> bool {
        let [w, h] = self.render;
        w > 0 && h > 0 && width == i64::from(w.min(16384)) && height == i64::from(h.min(16384))
    }
}

pub(crate) fn bridge() -> io::Result<Command> {
    let packaged = std::env::current_exe()?
        .with_file_name("bridge")
        .join("CuiGuang.StudioBridge.exe");
    let mut command = if packaged.is_file() {
        Command::new(packaged)
    } else {
        let mut command = Command::new("dotnet");
        command.arg(PathBuf::from(env!("CARGO_MANIFEST_DIR")).join(
            "../CuiGuang.StudioBridge/bin/Release/net10.0-windows/CuiGuang.StudioBridge.dll",
        ));
        command
    };
    command.creation_flags(0x08000000);
    Ok(command)
}

fn spawn_bridge(handle: HWND) -> io::Result<(mpsc::Sender<Value>, async_channel::Receiver<Value>)> {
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
                if event["deviceReset"] == true || event["fatal"] == true {
                    crate::diagnostics::report(event["message"].as_str().unwrap_or("视口异常"));
                }
                if let Some(file) = &mut trace
                    && event["kind"] == "flightFrame"
                {
                    let _ = writeln!(file, "{line}");
                } else if events.send_blocking(event).is_err() {
                    break;
                }
            }
        }
        match child.wait() {
            Ok(status) if status.success() => {}
            Ok(status) => crate::diagnostics::report(format_args!("视口进程异常退出，{status}")),
            Err(error) => crate::diagnostics::report(format_args!("无法获取视口退出码，{error}")),
        }
        let _ = events.send_blocking(json!({"kind":"disconnected"}));
    });
    Ok((send, messages))
}

impl Viewport {
    pub fn toolbar_visible(&self) -> bool {
        let Some(clip) = self.clip.get() else {
            return false;
        };
        let [left, right] = clip.holes;
        self.placement.get().visible
            && left[2] < right[0]
            && clip.holes.iter().all(|hole| {
                hole[0] >= 0 && hole[1] >= 0 && hole[2] <= clip.size[0] && hole[3] <= clip.size[1]
            })
    }

    pub fn screen_center(&self) -> Option<(i32, i32)> {
        let mut rect = windows_sys::Win32::Foundation::RECT::default();
        // Only capture the mouse while this child belongs to the foreground
        // window. GetWindowRect and SetCursorPos both use physical pixels.
        unsafe {
            if !self.placement.get().visible
                || GetAncestor(self.handle, GA_ROOT) != GetForegroundWindow()
                || IsWindowVisible(self.handle) == 0
                || GetWindowRect(self.handle, &mut rect) == 0
            {
                return None;
            }
        }
        Some((
            rect.left + (rect.right - rect.left) / 2,
            rect.top + (rect.bottom - rect.top) / 2,
        ))
    }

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
        let (send, messages) = spawn_bridge(handle)?;
        Ok((
            Self {
                handle,
                panes: Rc::default(),
                sender: Rc::new(RefCell::new(send)),
                placement: Rc::default(),
                clip: Rc::default(),
                preview: Rc::default(),
                bounds: Rc::default(),
            },
            messages,
        ))
    }

    pub fn restart(&self) -> io::Result<async_channel::Receiver<Value>> {
        let (send, messages) = spawn_bridge(self.handle)?;
        *self.sender.borrow_mut() = send;
        self.hide_companions();
        self.preview.borrow_mut().take();
        let previous = self.placement.replace(Placement::default());
        let [_, _, w, h] = previous.rect;
        if w > 0 && h > 0 {
            // Re-hide the child HWND until the new bridge presents a matching frame.
            // SAFETY: executed on the parent UI thread and self.handle is owned by parent.
            unsafe {
                SetWindowPos(
                    self.handle,
                    HWND_TOP,
                    previous.rect[0],
                    previous.rect[1],
                    w,
                    h,
                    SWP_NOACTIVATE | SWP_HIDEWINDOW,
                );
            }
            self.placement.set(Placement { visible: false, ..previous });
            let [width,height] = previous.render;
            self.post(json!({"op":"size","width":width,"height":height,"gameSafe":previous.safe}));
        }
        Ok(messages)
    }

    pub fn post(&self, command: Value) {
        let _ = self.sender.borrow().send(command);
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

    // Direct3D presents into a native child window above the GPUI surface.
    // Cut out only the two measured control clusters, keeping the full field
    // of view (and therefore picking and the gizmo's coordinates) unchanged.
    fn clip_toolbar(&self, next: Option<ViewportClip>) {
        if self.clip.get() == next {
            return;
        }
        // SAFETY: runs on the owning UI thread. A successful SetWindowRgn
        // transfers the region to Windows. Temporary regions remain ours.
        unsafe {
            let mut mask = null_mut();
            if let Some(c) = next {
                mask = CreateRectRgn(0, 0, c.size[0], c.size[1]);
                if mask.is_null() {
                    return;
                }
                for [l, t, r, b] in c.holes {
                    let hole = CreateRoundRectRgn(l, t, r + 1, b + 1, c.corner, c.corner);
                    let ok = !hole.is_null() && CombineRgn(mask, mask, hole, RGN_DIFF) != 0;
                    if !hole.is_null() {
                        DeleteObject(hole);
                    }
                    if !ok {
                        DeleteObject(mask);
                        return;
                    }
                }
            }
            if SetWindowRgn(self.handle, mask, 1) != 0 {
                self.clip.set(next);
            } else if !mask.is_null() {
                DeleteObject(mask);
            }
        }
    }

    pub fn arrange(
        &self,
        bounds: Bounds<Pixels>,
        scale: f32,
        ready: bool,
        controls: [Bounds<Pixels>; 2],
        device: Option<([i32; 2], bool)>,
    ) {
        self.bounds.set(bounds);
        let [x, y, w, h] = physical_rect(bounds, scale);
        self.clip_toolbar(ViewportClip::measure([x, y, w, h], controls, scale));
        // Allocate the real swap-chain size immediately, but keep the child
        // hidden until it owns a complete frame. WS_CLIPCHILDREN would otherwise
        // punch an unpainted hole through the editor during renderer startup.
        let mut next = Placement::new([x, y, w, h], ready);
        if let Some((target, safe)) = device {
            if target[0] > 0 && w > 0 && h > 0 { next.render = target; }
            next.safe = safe;
        }
        let old = self.placement.replace(next);
        if old != next {
            let visibility = if next.visible {
                SWP_SHOWWINDOW
            } else {
                SWP_HIDEWINDOW
            };
            // Keep the preview above the scene even if moving the left or top
            // edge changes only the main window's rect, leaving the inset fixed.
            // SAFETY: GPUI arranges the child on its owning UI thread.
            unsafe {
                SetWindowPos(
                    self.handle,
                    HWND_TOP,
                    x,
                    y,
                    w,
                    h,
                    SWP_NOACTIVATE | SWP_NOZORDER | visibility,
                );
            }
            if old.render != next.render || old.safe != next.safe {
                let [width,height] = next.render;
                self.post(json!({"op":"size","width":width,"height":height,"gameSafe":next.safe}));
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn toolbar_exclusions_follow_the_viewport_origin_and_dpi() {
        use gpui::{point, px, size};
        let view = [300, 150, 1350, 750];
        let a = Bounds::new(point(px(208.), px(108.)), size(px(120.), px(32.)));
        let b = Bounds::new(point(px(800.), px(108.)), size(px(192.), px(32.)));
        let clip = ViewportClip::measure(view, [a, b], 1.5).unwrap();
        assert_eq!(clip.holes, [[12, 12, 192, 60], [900, 12, 1188, 60]]);
        assert!(ViewportClip::measure(view, [Bounds::default(); 2], 1.5).is_none());
    }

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
