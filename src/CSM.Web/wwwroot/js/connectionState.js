window.csmConnectionState = (() => {
    function isOnline() {
        return navigator.onLine;
    }

    function registerConnectionHandlers(dotNetReference) {
        window.addEventListener("online", () => {
            dotNetReference.invokeMethodAsync("OnOnline");
        });

        window.addEventListener("offline", () => {
            dotNetReference.invokeMethodAsync("OnOffline");
        });
    }

    return {
        isOnline,
        registerConnectionHandlers
    };
})();
