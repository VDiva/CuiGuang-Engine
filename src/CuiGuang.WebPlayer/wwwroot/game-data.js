// The browser runtime delegates authenticated decryption to Web Crypto.
export async function importKey(bytes) {
    if (!globalThis.crypto?.subtle)
        throw Error("加载加密游戏数据需要 Web Crypto。请使用 HTTPS 或本机 127.0.0.1 访问。");
    return crypto.subtle.importKey("raw", bytes, "AES-GCM", false, ["decrypt"]);
}

export async function decrypt(key, nonce, block) {
    try {
        return {plain:new Uint8Array(await crypto.subtle.decrypt({name:"AES-GCM", iv:nonce}, key, block))};
    } catch {
        throw Error("游戏数据包校验失败，请重新获取完整的 game.cgdata。");
    }
}
