//! CPU kernels shared by the editor, the standalone player and standalone tools.
//! No ownership crosses the ABI. Pointers are borrowed only for the duration of a call.
mod picking;
mod simulation;
mod visibility;

// Reserve CPU capacity for the renderer and the managed runtime. Small jobs stay on the caller.
fn workers() -> Option<&'static rayon::ThreadPool> {
    static POOL: std::sync::OnceLock<Option<rayon::ThreadPool>> = std::sync::OnceLock::new();
    POOL.get_or_init(|| {
        let cpus = std::thread::available_parallelism().ok()?.get();
        if cpus < 4 {
            return None;
        }
        rayon::ThreadPoolBuilder::new()
            .num_threads((cpus / 2).min(6))
            .thread_name(|i| format!("CuiGuang-{i}"))
            .build()
            .ok()
    })
    .as_ref()
}

#[no_mangle]
pub extern "C" fn cg_abi_version() -> u32 {
    3
}
