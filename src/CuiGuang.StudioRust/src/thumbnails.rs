//! The virtualized asset grid asks only for visible tiles. All process startup,
//! disk hashing and rendering happen away from the GPUI and viewport threads.
use super::*;
use gpui::{Entity, RetainAllImageCache};
use std::{
    cell::{OnceCell, RefCell},
    collections::{HashMap, HashSet},
    path::Path,
    sync::{Arc, Weak, mpsc},
    time::Instant,
};

const DEFAULT_CAPACITY: usize = 256;

struct Tile {
    image: Option<PathBuf>,
    cache: Entity<RetainAllImageCache>,
    last_used: Instant,
    retry: Option<Instant>,
    token: Arc<()>,
}

struct Request {
    source: PathBuf,
    root: PathBuf,
    token: Weak<()>,
}

#[derive(Default)]
pub(crate) struct Cache {
    tiles: RefCell<HashMap<PathBuf, Tile>>,
    queue: OnceCell<mpsc::Sender<Request>>,
    capacity: usize,
}

fn ext(path: &Path) -> String {
    path.extension()
        .unwrap_or_default()
        .to_string_lossy()
        .to_ascii_lowercase()
}

#[derive(Default)]
pub(crate) struct Changes {
    paths: HashSet<PathBuf>,
    material: bool,
    prefab_input: bool,
    gltf_input: bool,
}

impl Changes {
    pub fn new(paths: &[PathBuf]) -> Self {
        let mut batch = Self::default();
        for path in paths {
            let mut asset = PathBuf::from(path.as_os_str().to_ascii_lowercase());
            if asset.extension().is_some_and(|s| s == "meta") {
                asset.set_extension("");
            }
            match asset.extension().and_then(|s| s.to_str()) {
                Some("cgmat") => batch.material = true,
                Some("obj" | "glb" | "gltf" | "cgmi") => batch.prefab_input = true,
                Some("bin" | "png" | "jpg" | "jpeg" | "bmp" | "webp" | "ktx2") => batch.gltf_input = true,
                _ => {}
            }
            batch.paths.insert(asset);
        }
        batch
    }

    pub fn touches(&self, file: &Path) -> bool {
        let file = PathBuf::from(file.as_os_str().to_ascii_lowercase());
        self.paths.is_empty() || file.ancestors().any(|p| self.paths.contains(p))
    }

    pub fn affected(&self, file: &Path) -> bool {
        if self.touches(file) {
            return true;
        }
        match file.extension() {
            Some(s) if s.eq_ignore_ascii_case("cgmi") => self.material,
            Some(s) if s.eq_ignore_ascii_case("gltf") || s.eq_ignore_ascii_case("fbx") => self.gltf_input,
            Some(s) if s.eq_ignore_ascii_case("prefab") => self.gltf_input || self.material || self.prefab_input,
            _ => false,
        }
    }
}

impl Cache {
    // A large display at minimum zoom can show hundreds of tiles at once.
    // Include a spare row for the virtual list's separate measurement pass.
    pub(crate) fn reserve_visible(&mut self, rows: usize, columns: usize) {
        self.capacity = self.capacity.max((rows + 1) * columns);
    }

    pub(crate) fn changed(&mut self, paths: &[PathBuf]) {
        // Dropping a token also cancels queued work. A late response must not
        // replace a newly requested generation of the same path.
        if paths.is_empty() {
            self.capacity = DEFAULT_CAPACITY;
        }
        let batch = Changes::new(paths);
        self.tiles.get_mut().retain(|file, _| !batch.affected(file));
    }

    pub(crate) fn lookup(
        &self,
        root: &Path,
        source: &Path,
        image: bool,
        cx: &mut Context<Studio>,
    ) -> Option<(PathBuf, Entity<RetainAllImageCache>)> {
        if !image
            && !matches!(
                ext(source).as_str(),
                "obj"
                    | "glb"
                    | "fbx"
                    | "cgmodel"
                    | "gltf"
                    | "prefab"
                    | "cgmat"
                    | "cgmi"
                    | "cganim"
                    | "cgrig2d"
                    | "cgfx"
                    | "cgstate"
            )
        {
            return None;
        }
        let mut tiles = self.tiles.borrow_mut();
        let now = Instant::now();
        if let Some(tile) = tiles.get_mut(source) {
            tile.last_used = now;
            if tile.retry.is_none_or(|retry| retry > now) {
                return tile.image.clone().map(|path| (path, tile.cache.clone()));
            }
        } else if tiles.len() >= self.capacity.max(DEFAULT_CAPACITY)
            && let Some(oldest) = tiles
                .iter()
                .min_by_key(|(_, tile)| tile.last_used)
                .map(|(p, _)| p.clone())
        {
            tiles.remove(&oldest);
        }
        let token = Arc::new(());
        let cache = RetainAllImageCache::new(cx);
        {
            let queue = self.queue.get_or_init(|| start(cx));
            queue
                .send(Request {
                    source: source.to_owned(),
                    root: root.to_owned(),
                    token: Arc::downgrade(&token),
                })
                .ok()?;
        }
        tiles.insert(
            source.to_owned(),
            Tile {
                image: None,
                last_used: now,
                cache,
                retry: None,
                token,
            },
        );
        None
    }
}

fn start(cx: &mut Context<Studio>) -> mpsc::Sender<Request> {
    let (queue, jobs) = mpsc::channel::<Request>();
    let (send, ready) = async_channel::unbounded();
    let _ = std::thread::Builder::new()
        .name("asset-thumbnails".into())
        .spawn(move || {
            let mut worker = None;
            loop {
                let request = match jobs.recv_timeout(Duration::from_secs(25)) {
                    Ok(job) => job,
                    Err(mpsc::RecvTimeoutError::Disconnected) => break,
                    Err(mpsc::RecvTimeoutError::Timeout) => {
                        worker = None; // Release idle D3D resources.
                        continue;
                    }
                };
                if request.token.strong_count() == 0 {
                    continue;
                }
                // A large model can fill the worker's GPU memory while the
                // user is only scrolling past it. Leave it as a file icon;
                // the inspector has an explicit full-preview command.
                if model_studio::renderable(&request.source)
                    && request.source.metadata().is_ok_and(|f| f.len() >= 16 * 1024 * 1024)
                {
                    if send.send_blocking((request, None)).is_err() {
                        break;
                    }
                    continue;
                }
                if worker.is_none() {
                    worker = viewport::Worker::open("--thumbnail-worker").ok();
                }
                let result = worker.as_mut().and_then(|child| {
                    child.request(&json!({"root":request.root,"source":request.source})).ok()
                });
                if result.is_none() {
                    worker = None; // Broken pipe or an old bridge: try again on the next request.
                }
                let path = result.and_then(|data| data["path"].as_str().map(PathBuf::from));
                if send.send_blocking((request, path)).is_err() {
                    break;
                }
            }
        });
    cx.spawn(async move |studio, cx| {
        while let Ok((request, path)) = ready.recv().await {
            if studio
                .update(cx, |s, cx| {
                    let mut tiles = s.session.thumbnails.tiles.borrow_mut();
                    if let Some(tile) = tiles.get_mut(&request.source)
                        && request.token.ptr_eq(&Arc::downgrade(&tile.token))
                    {
                        tile.retry = path
                            .is_none()
                            .then(|| Instant::now() + Duration::from_secs(30));
                        // Windows installations without a WebP codec still
                        // have GPUI's built-in decoder as a fallback.
                        tile.image = path.or_else(|| {
                            (ext(&request.source) == "webp").then(|| request.source.clone())
                        });
                        cx.notify();
                    }
                })
                .is_err()
            {
                break;
            }
        }
    })
    .detach();
    queue
}

#[test]
fn invalidation_covers_material_parents_and_external_mesh_inputs() {
    let affected =
        |file: &str, changed: &str| Changes::new(&[changed.into()]).affected(Path::new(file));
    let file = "Materials/Fabric.cgmi";
    assert!(affected(file, "Base.CGMAT"));
    assert!(affected(file, "Base.cgmat.meta"));
    assert!(affected(file, "Materials"));
    assert!(!affected(file, "Code.cs"));
    assert!(affected("Robot.gltf", "Robot.bin"));
    assert!(affected("Robot.FBX", "Body.PNG"));
    assert!(affected("Robot.gltf", "Body.BIN.meta"));
    assert!(affected("Robot.prefab", "Robot.glb"));
}

#[test]
fn sidecar_edits_invalidate_the_source_itself() {
    let changes = Changes::new(&[
        "Base.CGMAT.meta".into(),
        "Mesh.GLTF.META".into(),
        "face.png.meta".into(),
    ]);
    for file in ["Base.cgmat", "mesh.gltf", "face.png"] {
        assert!(changes.affected(Path::new(file)));
    }
    assert!(!changes.affected(Path::new("Nearby.cgmat")));
    assert!(Changes::new(&[]).affected(Path::new("Nearby.cgmat")));
}
