const enableHandlers = new WeakMap();

export function getTimeZone() {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
}

export async function preparePush() {
    if (!("serviceWorker" in navigator) || !("PushManager" in window) || !("Notification" in window)) {
        return { supported: false };
    }

    await navigator.serviceWorker.register("/workout-reminder-worker.js");
    const registration = await navigator.serviceWorker.ready;
    const subscription = await registration.pushManager.getSubscription();
    return { supported: true, permission: Notification.permission, endpoint: subscription?.endpoint };
}

export function bindEnableButton(button, publicKey, component) {
    unbindEnableButton(button);
    const handler = async () => {
        button.disabled = true;
        try {
            // Safari requires the permission prompt to run directly in the click handler.
            if (await Notification.requestPermission() !== "granted") {
                await component.invokeMethodAsync("PushPermissionDeclined", Notification.permission);
                return;
            }

            const registration = await navigator.serviceWorker.ready;
            const base64 = publicKey.replace(/-/g, "+").replace(/_/g, "/");
            const applicationServerKey = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
            let subscription = await registration.pushManager.getSubscription();
            if (subscription && !matchesKey(subscription, applicationServerKey)) {
                await subscription.unsubscribe();
                subscription = null;
            }
            subscription ??= await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey });
            const { endpoint, keys } = subscription.toJSON();
            await component.invokeMethodAsync("EnablePush", { endpoint, publicKey: keys.p256dh, authSecret: keys.auth });
        } catch {
            await component.invokeMethodAsync("PushSetupFailed");
        } finally {
            button.disabled = false;
        }
    };
    enableHandlers.set(button, handler);
    button.addEventListener("click", handler);
}

export function unbindEnableButton(button) {
    const handler = enableHandlers.get(button);
    if (handler) button.removeEventListener("click", handler);
    enableHandlers.delete(button);
}

export async function unsubscribe(endpoint) {
    const registration = await navigator.serviceWorker.ready;
    const current = await registration.pushManager.getSubscription();
    if (current?.endpoint === endpoint) await current.unsubscribe();
}

function matchesKey(subscription, expectedKey) {
    const key = new Uint8Array(subscription.options.applicationServerKey);
    return key.length === expectedKey.length && key.every((byte, index) => byte === expectedKey[index]);
}
