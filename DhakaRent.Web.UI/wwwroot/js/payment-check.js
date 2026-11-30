document.addEventListener('submit', event => {
    if (!event.target.matches('form[data-check-payment]')) return;
    event.target.querySelector('button').disabled = true;
    event.target.querySelector('[role=status]').textContent = 'Checking with SSLCOMMERZ…';
});
window.addEventListener('pageshow', () => {
    for (const form of document.querySelectorAll('form[data-check-payment]')) {
        form.querySelector('button').disabled = false;
        form.querySelector('[role=status]').textContent = '';
    }
});
