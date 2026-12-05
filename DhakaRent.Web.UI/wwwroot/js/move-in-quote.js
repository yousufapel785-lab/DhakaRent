const moveIn = document.querySelector("[data-quote-rent]");
if (moveIn) {
    const output = moveIn.form.querySelector("[data-first-rent]");
    const currency = new Intl.NumberFormat("en-BD", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    function updateQuote() {
        if (!moveIn.value || !moveIn.validity.valid) {
            output.textContent = "Choose an available move-in date to see the rent.";
            return;
        }
        const [year, month, day] = moveIn.value.split("-").map(Number);
        const days = new Date(Date.UTC(year, month, 0)).getUTCDate();
        const rentCents = Math.round(Number(moveIn.dataset.quoteRent) * 100);
        const firstCents = Math.round(rentCents * (days - day + 1) / days);
        const nextDue = new Date(Date.UTC(year, month, 10)).toLocaleDateString("en-GB", {
            day: "numeric", month: "short", year: "numeric", timeZone: "UTC"
        });
        output.textContent = `First rent ৳${currency.format(firstCents / 100)} + advance ৳${currency.format(rentCents / 100)} = ৳${currency.format((rentCents + firstCents) / 100)} before quoted utilities. Next monthly bill due ${nextDue}.`;
    }
    moveIn.addEventListener("input", updateQuote);
    updateQuote();
}
