let guides;
import { trainClassifier } from "./help-intent.js";

const chat = document.querySelector("#help-chat");
const open = document.querySelector("[data-open-help]");
const log = chat.querySelector(".help-log");
const input = chat.querySelector("#help-question");
const topics = chat.querySelector("[data-topics]");
const language = chat.querySelector("[data-language]");
const role = chat.dataset.role;
const roleNames = { admin: "Admin", owner: "Property Owner", tenant: "Tenant", guest: "Guest" };
const available = g => g.roles.includes(role) || g.roles.includes("all");
const defaults = {
    guest: ["overview", "find", "register"], tenant: ["apply", "estimate", "bills"],
    owner: ["listing", "approve", "reports"], admin: ["review", "verify", "issues"]
};
let lang = "en";
let rank;
let previous;
let step = 0;
let ready;
let sequence = 0;
const t = (en, bn) => lang === "bn" ? bn : en;
function element(tag, text, css) {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    if (css) node.className = css;
    return node;
}
function bubble(text, question = false) {
    const node = element("div", text, question ? "help-question" : "help-answer");
    node.lang = lang;
    node.setAttribute("aria-label", question ? "Your question" : "DhakaRent");
    log.append(node);
    while (log.childElementCount > 35) log.firstElementChild.remove();
    return node;
}
function scrollTo(node) { node.scrollIntoView({ block: "nearest" }); }
function button(parent, text, callback) {
    const btn = element("button", text);
    btn.type = "button";
    btn.addEventListener("click", callback);
    parent.append(btn);
}
function picks(node, items) {
    const list = element("div", "", "help-picks");
    for (const g of items) button(list, g.title[lang], () => { sequence++; bubble(g.title[lang], true); answer(g); });
    node.append(list);
}
function menu(all = false) {
    const node = bubble(all ? t("Choose a topic", "একটি বিষয় বাছুন") :
        t("What would you like to do as " + roleNames[role] + "?", roleNames[role] + " হিসেবে কোন কাজে সাহায্য চান?"));
    picks(node, all ? guides.filter(available) : defaults[role].map(id => guides.find(g => g.id === id)));
    scrollTo(node);
}
function answer(guide, single = false) {
    previous = guide;
    if (!single) step = 0;
    const node = bubble();
    node.append(element("strong", guide.title[lang]));
    const steps = guide.steps[lang];
    const list = element("ol");
    if (single) list.start = step + 1;
    for (const line of single ? [steps[step]] : steps) list.append(element("li", line));
    node.append(list);
    const allowed = available(guide);
    if (!allowed) node.append(element("p", t("Available to ", "এই সুবিধা ব্যবহার করেন ") + guide.roles.map(r => roleNames[r]).join(" / ") + "."));
    if (allowed || role === "guest") {
        const link = element("a", allowed ? t("Open page", "সংশ্লিষ্ট পেজ খুলুন") : t("Log in to continue", "লগইন করুন"));
        link.href = chat.dataset.base + (allowed ? guide.path : "Account/Login");
        node.append(link);
    }
    const actions = element("div", "", "help-picks");
    if (!single || step < steps.length - 1) {
        button(actions, single ? t("Next step", "পরের ধাপ") : t("Walk me through it", "এক ধাপ করে দেখান"), () => {
            step = single ? list.start : 0;
            answer(guide, true);
        });
    }
    node.append(actions);
    scrollTo(node);
}
function setLanguage(value) {
    lang = value;
    language.textContent = t("বাংলা", "English");
    language.lang = t("bn", "en");
    topics.textContent = t("Topics", "বিষয়সমূহ");
    input.placeholder = t("Ask how to use DhakaRent…", "DhakaRent নিয়ে প্রশ্ন লিখুন…");
    chat.querySelector("[type=submit]").textContent = t("Send", "পাঠান");
}
async function respond(question) {
    const turn = ++sequence;
    if (/\p{Script=Bengali}/u.test(question) || /\b(kivabe|kibhabe|korbo|basa|vara|bhara|amar|ami|kothay|dekhbo|koto)\b/i.test(question)) setLanguage("bn");
    bubble(question, true);
    if (/^(hi|hello|help|menu|topics|সাহায্য|হ্যালো|কী করতে পারি)[!?.\s]*$/iu.test(question)) return menu(true);
    if (previous && /^(next( step)?|then what|continue|erpor( ki korbo)?|tarpor( ki korbo)?|তারপর( কি করব)?|পরের ধাপ)[?!.\s]*$/iu.test(question)) {
        if (step < previous.steps[lang].length - 1) { step++; return answer(previous, true); }
        return menu();
    }
    if (previous && /^(repeat|again|abar|আবার|বাংলায়|বাংলায়|in english|in bangla)[?!.\s]*$/iu.test(question)) {
        if (/in english/i.test(question)) setLanguage("en");
        if (/in bangla/i.test(question)) setLanguage("bn");
        return answer(previous);
    }
    rank ??= trainClassifier(guides);
    const results = rank(question, role, previous?.id);
    const [top, second] = results;
    if (chat.dataset.modelUrl) {
        const status = bubble(t("Looking up the steps…", "ধাপগুলো খুঁজছি…"));
        const form = new FormData(chat.querySelector("form"));
        form.set("question", question);
        form.set("language", lang);
        form.set("previous", previous?.id || "");
        for (const result of results.slice(0, 5)) form.append("candidates", result.guide.id);
        try {
            const response = await fetch(chat.dataset.modelUrl, { method: "POST", body: form });
            if (response.ok && response.status !== 204) {
                const reply = await response.json();
                const source = guides.find(g => g.id === reply.topic);
                if (turn === sequence && source && reply.steps?.length) {
                    return answer({ ...source, steps: { ...source.steps, [lang]: reply.steps } });
                }
            }
        } catch { /* The local classifier can answer without the optional model. */ }
        finally { status.remove(); }
        if (turn !== sequence) return;
    }
    if (top.score >= .27 && (top.score - second.score > .045 || top.score > .74)) return answer(top.guide);
    const node = bubble(top.score >= .14 ? t("Which of these did you mean?", "কোন বিষয়টি বোঝাতে চেয়েছেন?") :
        t("I couldn’t match that to a DhakaRent task. Try a menu name or choose a topic.", "প্রশ্নটি কোন কাজের সঙ্গে মেলে বুঝতে পারিনি। মেনুর নাম লিখুন বা একটি বিষয় বাছুন।"));
    picks(node, top.score >= .14 ? results.slice(0, 3).map(r => r.guide) : defaults[role].map(id => guides.find(g => g.id === id)));
    scrollTo(node);
}
open.addEventListener("click", async () => {
    chat.showModal();
    if (!guides) {
        input.disabled = true;
        topics.disabled = true;
        language.disabled = true;
        try {
            ready ??= fetch(chat.dataset.guides).then(response => {
                if (!response.ok) throw new Error();
                return response.json();
            });
            guides = await ready;
            menu();
        } catch {
            ready = null;
            bubble("Help could not load. Close the assistant and try again.");
            return;
        } finally {
            input.disabled = !guides;
            topics.disabled = !guides;
            language.disabled = !guides;
        }
    }
    if (chat.open) input.focus();
});
topics.addEventListener("click", () => { sequence++; menu(true); });
language.addEventListener("click", () => {
    sequence++;
    setLanguage(lang === "en" ? "bn" : "en");
    if (previous) answer(previous); else menu();
});
chat.querySelector("form").addEventListener("submit", e => {
    e.preventDefault();
    const question = input.value.trim();
    if (!guides || !question) return;
    input.value = "";
    respond(question);
    input.focus();
});
