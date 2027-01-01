let pending;
export async function show(host, client_id, nonce, receiver) {
    if (!window.google?.accounts?.id) {
        pending ??= new Promise((resolve, reject) => {
            const script = document.createElement("script");
            script.src = "https://accounts.google.com/gsi/client";
            script.onload = resolve;
            script.onerror = () => { pending = null; reject(new Error("Google unavailable")); };
            document.head.appendChild(script);
        });
        await pending;
    }
    if (!host.isConnected) return;
    host.replaceChildren();
    google.accounts.id.initialize({
        client_id, nonce, auto_select: false, ux_mode: "popup",
        callback: response => {
            if (host.isConnected && response.credential)
                receiver.invokeMethodAsync("Selected", response.credential);
        }
    });
    google.accounts.id.renderButton(host, { type: "standard", text: "continue_with", size: "large" });
}
