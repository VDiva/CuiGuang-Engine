//! Auxiliary surfaces belong to the same desktop window as the primary view.
//! The bridge renders directly to each HWND. Only layout changes cross the pipe.
use super::*;
use gpui::{Point, point, px, size};

#[derive(Default)]
pub(super) struct Pane {
    handle: HWND,
    placement: Placement,
    preview: bool,
    bounds: Bounds<Pixels>,
}

fn inset(bounds: Bounds<Pixels>) -> Option<Bounds<Pixels>> {
    let width = f32::from(bounds.size.width);
    let height = f32::from(bounds.size.height);
    // Keep the usual one-third width, shrinking to at most half of a compact pane.
    let w = (width * 0.32).clamp(128.,360.).min(width * 0.5).min(height * 8. / 9.).floor();
    if w < 128. { return None; }
    let h = (w * 9. / 16.).round();
    Some(Bounds::new(point(bounds.right() - px(w + 12.), bounds.bottom() - px(h + 12.)), size(px(w),px(h))))
}

impl Viewport {
    pub(crate) fn pane_point(&self,index:usize,p:Point<Pixels>)->Option<[f32;2]> {
        crate::asset_menu::viewport_point(self.panes.borrow()[index].bounds,p)
    }
    pub(crate) fn over_preview(&self, p: Point<Pixels>) -> bool {
        let panes=self.panes.borrow();
        panes[0].preview && panes[0].placement.visible && panes[0].bounds.contains(&p)
    }

    pub(crate) fn hide_companions(&self) {
        for i in 0..3 { self.arrange_pane(i,None,1.,false); }
    }

    pub(crate) fn single_view(&self, bounds: Bounds<Pixels>, scale: f32, preview: bool) {
        self.arrange_pane(0, if preview { inset(bounds) } else { None }, scale, true);
        self.arrange_pane(1,None,1.,false);
        self.arrange_pane(2,None,1.,false);
    }

    pub(crate) fn arrange_pane(&self, index:usize, bounds: Option<Bounds<Pixels>>, scale:f32, preview:bool) {
        let mut panes=self.panes.borrow_mut();
        let p=&mut panes[index];
        let b=bounds.unwrap_or_default();
        let rect=physical_rect(b,scale);
        let placement=Placement::new(rect,bounds.is_some());
        p.bounds=b;
        if p.placement==placement && (!placement.visible || p.preview==preview) {return;}
        let [x,y,w,h]=rect;
        // All child HWND operations happen on the GPUI thread. The parent
        // destroys these children automatically, including on bridge restart.
        unsafe {
            if placement.visible && p.handle.is_null() {
                p.handle=CreateWindowExW(
                    WS_EX_NOACTIVATE,windows_sys::w!("STATIC"),null_mut(),
                    WS_CHILD | WS_DISABLED | WS_CLIPSIBLINGS,
                    0,0,1,1,GetParent(self.handle),null_mut(),GetModuleHandleW(null_mut()),null_mut()
                );
                if p.handle.is_null(){return;}
            }
            if p.handle.is_null(){return;}
            // A clear sky can blend into the scene. Put the border outside the
            // camera image so the swap chain still fills a 16:9 client area.
            let mut outer=windows_sys::Win32::Foundation::RECT { left:x, top:y, right:x+w, bottom:y+h };
            let mut flags=if placement.visible {SWP_SHOWWINDOW} else {SWP_HIDEWINDOW};
            if placement.visible {
                let style=GetWindowLongW(p.handle,GWL_STYLE) as u32;
                let next=if preview {style | WS_BORDER} else {style & !WS_BORDER};
                if style!=next {
                    SetWindowLongW(p.handle,GWL_STYLE,next as i32);
                    flags |= SWP_FRAMECHANGED;
                }
                if preview { AdjustWindowRectEx(&mut outer,next,0,WS_EX_NOACTIVATE); }
            }
            SetWindowPos(p.handle, HWND_TOP, outer.left,outer.top,outer.right-outer.left,outer.bottom-outer.top,
                SWP_NOACTIVATE|flags);
        }
        let handle=if placement.visible {p.handle as isize} else {0};
        let changed=p.placement.visible!=placement.visible || p.preview!=preview || p.placement.rect[2..]!=rect[2..];
        p.placement=placement;
        p.preview=preview;
        if changed {
            self.post(json!({"op":"auxViews","slot":index,"hwnd":handle,"width":w,"height":h,"preview":preview}));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pip_is_inside_scene_and_avoids_small_panes() {
        let bounds=Bounds::new(point(px(78.),px(65.)),size(px(1000.),px(500.)));
        let pip=inset(bounds).unwrap();
        assert_eq!(pip.size, size(px(320.),px(180.)));
        assert_eq!(pip.right(),bounds.right()-px(12.));
        assert_eq!(pip.bottom(),bounds.bottom()-px(12.));
        let compact=Bounds::new(bounds.origin,size(px(320.),px(160.)));
        assert_eq!(inset(compact).unwrap().size,size(px(128.),px(72.)));
        assert!(inset(Bounds::new(bounds.origin,size(px(240.),px(120.)))).is_none());
        assert!(inset(Bounds::default()).is_none());
    }
}
