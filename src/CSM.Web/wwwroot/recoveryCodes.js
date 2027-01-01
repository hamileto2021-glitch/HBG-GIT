export function show(dialog) {
    const field = dialog.querySelector("textarea");
    const status = dialog.querySelector("[data-result]");
    dialog.addEventListener("cancel", event => event.preventDefault());
    dialog.querySelector("[data-copy]").onclick = async () => {
        try {
            await navigator.clipboard.writeText(field.value);
            status.textContent = "Copied. Paste into your password manager.";
        } catch {
            field.focus();
            field.select();
            status.textContent = "Use your device’s Copy command on the selected codes.";
        }
    };
    dialog.querySelector("[data-save]").onclick = () => {
        const link = document.createElement("a");
        link.href = URL.createObjectURL(new Blob([field.value + "\n"], {type:"text/plain"}));
        link.download = "HBG-CSM-recovery.txt";
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 10000);
        status.textContent = "Check your downloads before confirming.";
    };
    dialog.showModal();
    // Also hide secrets if the server circuit disconnects.
    const clear = () => {
        field.value = field.defaultValue = "";
        dialog.close();
    };
    const timer = setTimeout(clear, 300000);
    const observer = new MutationObserver(() => {
        if (dialog.isConnected) return;
        clearTimeout(timer);
        observer.disconnect();
        window.removeEventListener("pagehide", clear);
        clear();
    });
    observer.observe(document.body, { childList: true, subtree: true });
    window.addEventListener("pagehide", clear, { once: true });
}
