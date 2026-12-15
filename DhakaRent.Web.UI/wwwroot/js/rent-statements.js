(() => {
    const form = document.querySelector('#statement-search');
    const period = form.elements.period;
    function showPeriod() {
        form.querySelectorAll('[data-periods]').forEach(field => {
            const active = field.dataset.periods.split(' ').includes(period.value);
            field.hidden = !active;
            field.querySelector('input').disabled = !active;
            field.querySelector('input').required = active;
        });
    }
    function showUnits() {
        const unit = form.elements.unitId;
        for (const option of unit.options) {
            const hide = Boolean(option.value && form.elements.buildingId.value && option.dataset.building !== form.elements.buildingId.value);
            if (hide && option.selected) unit.value = '';
            option.disabled = option.hidden = hide;
        }
    }
    period.addEventListener('change', showPeriod);
    form.elements.buildingId.addEventListener('change', showUnits);
    showPeriod();
    showUnits();

    const report = document.getElementById('rent-report');
    if (!report) return;
    const text = (element, selector) => element.querySelector(selector).textContent.trim();
    const lines = (element, selector) => Array.from(element.querySelectorAll(selector), e => e.textContent.trim());

    function pdfTable(table) {
        const body = Array.from(table.rows, (row, idx) =>
            Array.from(row.cells, (cell, col) => ({
                text: cell.textContent.trim(), bold: idx === 0,
                fillColor: idx === 0 ? '#eaf3ef' : undefined,
                alignment: col === row.cells.length - 1 ? 'right' : 'left'
            })));
        return { table: { headerRows: 1, widths: body[0].length === 2 ? ['*', 90] : body[0].length === 5 ? [90, 75, '*', 100, 75] : [90, '*', 90], body },
            layout: 'lightHorizontalLines', margin: [0, 3, 0, 7] };
    }
    function documentFor(singleMonth) {
        const content = [
            { text: 'DhakaRent AI · Rent statement', fontSize: 19, bold: true, color: '#145747' },
            text(report, '[data-owner]'), text(report, '[data-scope]'), text(report, '[data-period-label]'),
            { text: text(report, '[data-report-note]'), margin: [0, 6, 0, 6], fontSize: 9 }
        ];
        if (!singleMonth) {
            content.push(...lines(report, '[data-total]').map(t => ({ text: t, bold: true })));
            for (const section of report.querySelectorAll('[data-history-section]')) {
                content.push({ text: text(section, 'h3'), bold: true, margin: [0, 10, 0, 3] });
                content.push(...lines(section, '[data-history-row]').map(row => row.replace(/\s+/g, ' ')));
            }
        }
        const months = singleMonth ? [singleMonth] : report.querySelectorAll('[data-statement-month]');
        for (const month of months) {
            content.push({ text: text(month, 'h3'), fontSize: 15, bold: true, margin: [0, 12, 0, 3] },
                ...lines(month, '[data-month-total]'));
            for (const invoice of month.querySelectorAll('[data-invoice]')) {
                const tables = invoice.querySelectorAll('table');
                content.push({ text: text(invoice, '[data-title]'), bold: true, margin: [0, 10, 0, 2] },
                    text(invoice, '[data-tenant]'), pdfTable(tables[0]),
                    { text: 'Confirmed payments', bold: true },
                    tables[1] ? pdfTable(tables[1]) : 'No payment recorded.',
                    { text: text(invoice, '[data-invoice-total]'), bold: true });
            }
        }
        return { pageSize: 'A4', pageMargins: [36, 36, 36, 40], defaultStyle: { font: 'Noto', fontSize: 10 },
            info: { title: 'DhakaRent rent statement' }, content,
            footer: (page, pages) => ({ text: page + ' / ' + pages, alignment: 'right', margin: [0, 8, 36, 0], fontSize: 9 }) };
    }
    report.addEventListener('click', event => {
        const button = event.target.closest('[data-statement-action]');
        if (!button) return;
        if (button.dataset.statementAction === 'print') {
            window.print();
            return;
        }
        const status = document.querySelector('#pdf-status');
        const month = button.closest('[data-statement-month]');
        try {
            const path = new URL(report.dataset.fontRoot, location.href);
            const fonts = { Noto: { normal: new URL('NotoSansBengali-400.ttf', path).href,
                bold: new URL('NotoSansBengali-700.ttf', path).href } };
            const pdf = window.pdfMake.createPdf(documentFor(month), null, fonts);
            const periodName = month?.dataset.statementMonth ?? text(report, '[data-period-label]').replace(/[^a-zA-Z0-9]+/g, '-').replace(/-$/, '');
            status.textContent = 'Preparing PDF…';
            pdf.download('DhakaRent-' + periodName + '.pdf', () => { status.textContent = ''; });
        } catch {
            status.textContent = 'The PDF could not be opened. Refresh the page and try again.';
        }
    });
})();
