fn main() {
    println!("cargo:rerun-if-changed=studio.rc");
    println!("cargo:rerun-if-changed=../CuiGuang.Editor/CuiGuang.ico");

    embed_resource::compile("studio.rc", embed_resource::NONE)
        .manifest_required()
        .expect("failed to embed the Studio window icon");
}
