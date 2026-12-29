export function waitForMonaco(timeoutMs) {
    if (typeof monaco !== "undefined") {
        return Promise.resolve();
    }

    return new Promise((resolve, reject) => {
        const started = performance.now();
        const poll = () => {
            if (typeof monaco !== "undefined") {
                resolve();
                return;
            }

            if (performance.now() - started >= timeoutMs) {
                reject(new Error(
                    "Monaco editor script did not load. Ensure editor.main.js is included in the host page."));
                return;
            }

            setTimeout(poll, 25);
        };

        poll();
    });
}
