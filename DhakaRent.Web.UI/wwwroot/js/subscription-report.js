const reportButton = document.getElementById('subscription-pdf');
reportButton.addEventListener('click', async () => {
    const report = document.getElementById('subscription-report');
    const status = document.getElementById('pdf-status');
    reportButton.disabled = true;
    status.textContent = 'Preparing PDF…';
    try {
        const text = selector => report.querySelector(selector).textContent.trim();
        const content = [
            { text: 'DhakaRent · Subscription report', bold: true, fontSize: 18 },
            text('[data-heading]'), text('[data-scope]'), text('[data-note]'),
            { text: text('[data-total]'), bold: true }
        ];
        const renewals = report.querySelector('[data-renewals]');
        if (renewals) {
            content.push({ text: renewals.querySelector('h3').textContent, bold: true, margin: [0, 10, 0, 4] });
            for (const owner of renewals.querySelectorAll('p')) content.push(owner.innerText.trim());
        }
        for (const month of report.querySelectorAll('[data-month]')) {
            const body = Array.from(month.querySelector('table').rows, (row, i) =>
                Array.from(row.cells, cell => ({ text: cell.innerText.trim(), bold: i === 0 })));
            content.push({ text: month.querySelector('h3').textContent, bold: true, margin: [0, 10, 0, 4] },
                { table: { headerRows: 1, widths: ['*', 105, 115, 115, 70], body }, layout: 'lightHorizontalLines' });
        }
        const root = new URL(report.dataset.fontRoot, location.href);
        const fonts = { Noto: { normal: new URL('NotoSansBengali-400.ttf', root).href,
            bold: new URL('NotoSansBengali-700.ttf', root).href } };
        const pdf = window.pdfMake.createPdf({ content, pageSize: 'A4', pageOrientation: 'landscape',
            defaultStyle: { font: 'Noto', fontSize: 10 } }, null, fonts);
        const filename = 'DhakaRent-subscriptions-' + report.dataset.from + '-to-' + report.dataset.to + '.pdf';
        await new Promise(resolve => pdf.download(filename, resolve));
        status.textContent = '';
    } catch {
        status.textContent = 'Download failed. Refresh the report and try again.';
    } finally {
        reportButton.disabled = false;
    }
});
