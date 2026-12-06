self.addEventListener("push", event => {
    const reminder = event.data?.json();
    if (!reminder) return;

    const actions = [{ action: "dismiss", title: "Dismiss today" }];
    if (reminder.canKeepReminding) actions.push({ action: "keep", title: "Keep reminding" });

    event.waitUntil(self.registration.showNotification(reminder.title, {
        body: reminder.body,
        icon: "/images/baselogo-192.png",
        tag: `workout-${reminder.occurrenceId}`,
        renotify: true,
        actions,
        data: {
            url: `/ppl/${reminder.programId}/schedule`,
            occurrenceId: reminder.occurrenceId
        }
    }));
});

self.addEventListener("notificationclick", event => {
    const { url, occurrenceId } = event.notification.data;
    event.notification.close();

    event.waitUntil((async () => {
        if (event.action === "dismiss" || event.action === "keep") {
            try {
                const response = await fetch("/api/workout-reminders/action", {
                    method: "POST",
                    credentials: "omit",
                    headers: { "Content-Type": "application/json" },
                    body: JSON.stringify({ occurrenceId, action: event.action })
                });
                if (response.ok) return;
            } catch {
                // Open the same controls in the app if the notification action could not be saved.
            }
        }

        const destination = new URL(url, self.location.origin).href;
        const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
        const existing = windows.find(window => window.url === destination);
        if (existing) {
            await existing.navigate(destination);
            await existing.focus();
        } else {
            await self.clients.openWindow(destination);
        }
    })());
});
