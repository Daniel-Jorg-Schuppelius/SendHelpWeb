// Zeichnet die Diagramme mit Chart.js. Die Zahlen stehen als JSON an der Zeichenfläche und noch einmal als Tabelle
// darunter, deshalb fehlt ohne dieses Skript nur das Bild.
'use strict';
(() => {
    const geraet = window.matchMedia('(prefers-color-scheme: dark)');
    const dunkel = () => (document.documentElement.dataset.farben || (geraet.matches ? 'dunkel' : 'hell')) === 'dunkel';
    const ruhig = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    // Dieselben Töne wie in stil.css. Eine Zeichenfläche kennt light-dark() nicht.
    const farben = () => dunkel()
        ? { wert: '#338ced', dringend: '#e0685d', tinte: '#e8edf3', leise: '#9fabb9', linie: '#2d3845', flaeche: '#1a222c' }
        : { wert: '#257de0', dringend: '#cf4a40', tinte: '#111927', leise: '#55616f', linie: '#e2e7ed', flaeche: '#ffffff' };
    const schrift = { family: '"Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif', size: 12 };

    // Die Zahl steht am Ende jedes Balkens. Eine Achse mit Strichen braucht es dann nicht.
    const zahlen = {
        id: 'zahlen',
        afterDatasetsDraw: (bild, _, { texte, farbe, quer }) => {
            const g = bild.ctx;
            g.save();
            Object.assign(g, { fillStyle: farbe, font: `600 ${schrift.size}px ${schrift.family}`, textAlign: quer ? 'left' : 'center', textBaseline: quer ? 'middle' : 'bottom' });
            const summen = bild.data.labels.map((_, i) => bild.data.datasets.reduce((s, d) => s + (d.data[i] || 0), 0));
            const platz = bild.chartArea.width / summen.length;
            texte.forEach((text, i) => {
                const enden = bild.data.datasets.map((d, r) => d.data[i] ? bild.getDatasetMeta(r).data[i] : null).filter(Boolean);
                if (enden.length > 0) {
                    const ende = enden.at(-1);
                    // Was in einen höheren Nachbarn ragte, steht nur im Hinweis unter der Maus und in der Tabelle.
                    if (!quer && g.measureText(text).width > platz - 2 && Math.max(summen[i - 1] || 0, summen[i + 1] || 0) >= summen[i]) {
                        return;
                    }
                    g.fillText(text, quer ? ende.x + 6 : ende.x, quer ? ende.y : ende.y - 4);
                }
            });
            g.restore();
        },
    };

    const zeichnen = flaeche => {
        const d = JSON.parse(flaeche.dataset.diagramm);
        const f = farben();
        const quer = d.art === 'balken';
        const linie = d.art === 'linie';
        const geteilt = d.dringend.some(w => w > 0);
        const balken = (name, werte, farbe) => ({
            label: name, data: werte, backgroundColor: farbe, maxBarThickness: quer ? 18 : 32, borderRadius: 4,
            // Eine Haarlinie im Ton der Karte trennt die beiden Teile.
            borderColor: f.flaeche, borderWidth: geteilt ? { [quer ? 'left' : 'bottom']: 1 } : 0,
        });
        const reihen = linie
            ? [{ label: d.titel, data: d.werte, borderColor: f.wert, backgroundColor: f.wert, borderWidth: 2, pointRadius: 4, pointHoverRadius: 6, pointBorderColor: f.flaeche, pointBorderWidth: 2, tension: 0.25, spanGaps: true }]
            : geteilt
                ? [balken('kann nicht arbeiten', d.dringend, f.dringend), balken('übrige', d.werte.map((w, i) => (w ?? 0) - d.dringend[i]), f.wert)]
                : [balken(d.titel, d.werte, f.wert)];
        const namen = { grid: { display: false }, border: { color: f.linie, display: !quer }, ticks: { color: quer ? f.tinte : f.leise, font: schrift, maxRotation: 0 }, stacked: !linie };
        if (quer) {
            // Chart.js schnitte lange Kundennamen sonst vorn ab. Der volle Name steht im Hinweis unter der Maus.
            const g = flaeche.getContext('2d');
            const kurz = name => name.length > 32 ? `${name.slice(0, 31).trimEnd()}…` : name;
            g.font = `${schrift.size}px ${schrift.family}`;
            const breite = Math.max(...d.namen.map(n => g.measureText(kurz(n)).width)) + 16;
            namen.ticks.callback = (_, i) => kurz(d.namen[i]);
            namen.afterFit = achse => { achse.width = breite; };
        }
        const masse = { beginAtZero: true, stacked: !linie, display: linie, border: { display: false }, grid: { color: f.linie }, ticks: { color: f.leise, font: schrift, maxTicksLimit: 5, precision: 0 } };
        const ziel = (e, bild) => bild.getElementsAtEventForMode(e, 'index', { intersect: false, axis: quer ? 'y' : 'x' }).map(t => d.ziele[t.index]).find(Boolean);
        flaeche.parentElement.classList.add('gezeichnet');
        return new Chart(flaeche, {
            type: linie ? 'line' : 'bar',
            data: { labels: d.namen, datasets: reihen },
            plugins: linie ? [] : [zahlen],
            options: {
                indexAxis: quer ? 'y' : 'x', responsive: true, maintainAspectRatio: false, animation: ruhig ? false : { duration: 350 },
                interaction: { mode: 'index', intersect: false, axis: quer ? 'y' : 'x' },
                layout: { padding: quer ? { right: 56 } : { top: 20 } },
                scales: quer ? { x: masse, y: namen } : { x: namen, y: masse },
                onClick: (e, _, bild) => {
                    const wohin = ziel(e, bild);
                    if (wohin) {
                        location.href = wohin;
                    }
                },
                onHover: (e, _, bild) => { flaeche.style.cursor = ziel(e, bild) ? 'pointer' : 'default'; },
                plugins: {
                    legend: { display: false }, // Steht als Text über dem Bild.
                    zahlen: { texte: d.texte, farbe: f.tinte, quer },
                    tooltip: {
                        backgroundColor: f.tinte, titleColor: f.flaeche, bodyColor: f.flaeche, titleFont: { ...schrift, weight: 600 }, bodyFont: schrift, padding: 10, cornerRadius: 6, displayColors: false,
                        filter: (_, i) => i === 0,
                        callbacks: {
                            title: t => d.beschreibungen[t[0].dataIndex],
                            label: t => d.texte[t.dataIndex] + (d.dringend[t.dataIndex] ? `, davon ${d.dringend[t.dataIndex]} dringend` : ''),
                        },
                    },
                },
            },
        });
    };

    let bilder = [];
    const alle = () => {
        bilder.forEach(b => b.destroy());
        bilder = [...document.querySelectorAll('canvas[data-diagramm]')].map(zeichnen);
    };
    alle();
    geraet.addEventListener('change', alle);
    document.addEventListener('farben', alle);
})();
