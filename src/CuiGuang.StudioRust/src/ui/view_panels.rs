use super::*;
use views::Command;

impl Studio {
    pub(super) fn four_views(&self, primary: Div,ready:bool,cx:&mut Context<Self>)->Div {
        let names=&self.session.views.info.names;
        let header=|index:usize|{
            let active=index==0;
            let name=if names[index].is_empty() { ["透视","顶视","前视","右视"][index] }
                     else { names[index].as_str() };
            row().h(px(24.)).flex_none().px(px(7.)).gap(px(5.))
                .bg(rgb(if active {CURRENT} else {PANEL}))
                .child(icon(if active {"camera"} else {"grid"},if active {TEXT} else {BLUE},13.))
                .child(label(name, TEXT))
                .child(div().flex_1())
        };
        let pane=|slot:usize,cx:&mut Context<Self>| {
            let surface=self.viewport.clone();
            let title=header(slot+1).child(button("expand","交换",Action::EditView(Command::Swap(slot)),false,cx));
            column().flex_1().min_h_0().min_w_0().h_full().child(title)
                .child(div().relative().flex_1().min_h_0()
                    .child(canvas(|_,_,_|(),move |bounds,_,w,_|{
                        surface.arrange_pane(slot,ready.then_some(bounds),w.scale_factor(),false);
                    }).size_full())
                    .on_mouse_down(MouseButton::Left,cx.listener(move |s,e:&MouseDownEvent,w,cx|{
                        if !s.has_frame || s.loading || s.session.busy || !s.session.can_edit_views(){return;}
                        if e.click_count>=2 {
                            s.act(Action::EditView(Command::Swap(slot)),w,cx);
                        } else if let Some([x,y])=s.viewport.pane_point(slot,e.position) {
                            s.viewport.post(json!({"op":"editView","action":"pick","slot":slot,"x":x,"y":y,
                                "ctrl":e.modifiers.control,"shift":e.modifiers.shift}));
                        }
                    }))
                    .on_scroll(cx.listener(move |s,e:&ScrollEvent,_,_|{
                        if !s.has_frame || s.loading {return;}
                        let delta=f32::from(e.delta.pixel_delta(px(16.)).y)*0.015;
                        s.viewport.post(json!({"op":"editView","action":"zoom","slot":slot,"delta":delta}));
                    })))
        };
        let main=column().flex_1().min_w_0().min_h_0().h_full()
            .child(header(0).child(label("主视口",TEXT))).child(primary);
        let pair=||row().flex_1().min_h_0().gap(px(2.));
        column().flex_1().min_h_0().gap(px(2.)).bg(rgb(EDGE))
            .child(pair().child(main).child(pane(0,cx)))
            .child(pair().child(pane(1,cx)).child(pane(2,cx)))
    }
}
