// Read once before loading game scripts. A slot and its backup share one IndexedDB
// transaction, while the in-memory mirror is immediately available to synchronous C#.
export async function openSaves(applicationId){
    const cache=new Map();
    const namespace=applicationId || JSON.stringify([location.pathname,document.title]);
    let db, native=window.webkit?.messageHandlers?.cuiguangSlots;
    function failed(error){
        console.warn("CuiGuang save storage unavailable",error);
        const warning=document.querySelector("#storageWarning");
        warning.textContent="本机存储不可用，本次游戏进度和改键可能无法保留。";
        warning.hidden=false;
        document.body.dataset.storage="unavailable";
    }
    if(native){
        try{
            const entries=JSON.parse(await native.postMessage(""));
            for(const [path,json] of entries) if(typeof path==="string" && typeof json==="string") cache.set(path,json);
            document.body.dataset.storage="ready";
        }catch(error){
            native=null;
            failed(error);
        }
    }else try{
        db=await new Promise((resolve,reject)=>{
            const request=indexedDB.open("CuiGuang.Saves."+namespace,1);
            request.onupgradeneeded=()=>request.result.createObjectStore("slots");
            request.onsuccess=()=>resolve(request.result);
            request.onerror=()=>reject(request.error);
            request.onblocked=()=>reject(Error("Blocked save database"));
        });
        await new Promise((resolve,reject)=>{
            const tx=db.transaction("slots","readonly");
            const request=tx.objectStore("slots").openCursor();
            request.onsuccess=()=>{
                const cursor=request.result;
                if(!cursor) return;
                if(typeof cursor.value==="string") cache.set(cursor.key,cursor.value);
                cursor.continue();
            };
            tx.oncomplete=resolve;
            tx.onabort=()=>reject(tx.error);
        });
        document.body.dataset.storage="ready";
    }catch(error){
        db?.close();
        db=null;
        failed(error);
    }
    return {
        read(path){return cache.get(path) ?? null;},
        write(path,json,rotate){
            if(rotate) cache.set(path+".bak",cache.get(path));
            cache.set(path,json);
            if(native){
                native.postMessage(JSON.stringify([...cache])).catch(failed);
                return;
            }
            if(!db) return;
            let tx;
            try{
                tx=db.transaction("slots","readwrite");
                tx.onabort=()=>failed(tx.error);
                const store=tx.objectStore("slots");
                if(rotate) store.put(cache.get(path+".bak"),path+".bak");
                store.put(json,path);
            }catch(error){
                if(tx) tx.abort();
                failed(error);
            }
        }
    };
}
