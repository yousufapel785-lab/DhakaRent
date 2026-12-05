(() => {
    const search = document.getElementById("rental-search");
    const prompt = document.getElementById("account-prompt");

    function openSearch() {
        search.showModal();
        search.querySelector("input").focus();
    }

    document.querySelectorAll("[data-open-search]").forEach(button => {
        button.addEventListener("click", openSearch);
    });
    if (search.dataset.invalid === "true") openSearch();

    document.querySelectorAll("[data-account-prompt]").forEach(button => {
        button.addEventListener("click", () => {
            prompt.querySelector("p").textContent =
                "Register or log in with a tenant account to " + button.dataset.accountPrompt + ".";
            prompt.querySelectorAll("a").forEach(link => {
                const url = new URL(link.href);
                url.searchParams.set("returnUrl", button.dataset.returnUrl);
                link.href = url.href;
            });
            prompt.showModal();
        });
    });

    document.querySelectorAll(".shell-dialog").forEach(dialog => {
        dialog.querySelector("[data-close-dialog]").addEventListener("click", () => dialog.close());
        dialog.addEventListener("click", event => {
            const box = dialog.getBoundingClientRect();
            if (event.target === dialog && (event.clientX < box.left || event.clientX > box.right ||
                event.clientY < box.top || event.clientY > box.bottom)) dialog.close();
        });
    });

    const back = document.querySelector("[data-go-back]");
    if (back && document.referrer && new URL(document.referrer).origin === location.origin &&
        document.referrer !== location.href && history.length > 1) {
        back.addEventListener("click", event => {
            if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
            event.preventDefault();
            history.back();
        });
    }
})();

(() => {
    const bell = document.querySelector("[data-notice-url]");
    if (!bell) return;
    const panel = document.querySelector("#notice-panel");
    const body = panel.querySelector("[data-notice-body]");
    const dot = bell.querySelector(".notice-dot");
    let latest = 0;
    async function refresh(url, options = {}) {
        const request = ++latest;
        try {
            const response = await fetch(url, { cache: "no-store", ...options });
            if (request !== latest) return;
            if (response.redirected || !response.ok) throw new Error();
            const fragment = document.createElement("template");
            fragment.innerHTML = await response.text();
            const result = fragment.content.querySelector("[data-unread]");
            if (!result) throw new Error();
            if (request !== latest) return;
            dot.hidden = result.dataset.unread !== "true";
            bell.title = dot.hidden ? "Notifications" : "New notifications";
            bell.setAttribute("aria-description", bell.title);
            if (panel.matches(":popover-open")) body.replaceChildren(fragment.content);
        } catch {
            if (request === latest) body.textContent = "Updates could not be loaded. Open All notifications or try again.";
        }
    }
    if (!("showPopover" in panel)) {
        bell.addEventListener("click", () => location.assign(panel.querySelector(".notice-all").href));
        panel.hidden = true;
        return;
    }
    panel.addEventListener("toggle", e => {
        if (e.newState === "open") refresh(bell.dataset.noticeUrl);
        else body.textContent = "Loading updates…";
    });
    body.addEventListener("submit", e => {
        if (!e.target.matches("[data-read-notices]")) return;
        e.preventDefault();
        refresh(e.target.action, { method: "POST", body: new FormData(e.target) });
    });
    refresh(bell.dataset.noticeUrl);
})();
