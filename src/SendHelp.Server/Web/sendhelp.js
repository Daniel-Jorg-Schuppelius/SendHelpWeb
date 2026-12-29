// Hält offene Seiten auf dem Stand, zählt die Uhr und öffnet Meldungen und Suche ohne neues Laden.
// Alles geht auch ohne dieses Skript, dann aber mit einem Klick mehr. Es redet nur mit dem eigenen Server.
'use strict';
(() => {
    const $ = (auswahl, wo = document) => wo.querySelector(auswahl);
    const speicher = art => ({
        lesen: name => { try { return window[art].getItem(name); } catch { return null; } },
        setzen: (name, wert) => { try { window[art].setItem(name, wert); } catch { /* Dann eben nur für diese Seite. */ } },
    });
    const [sitzung, dauerhaft] = [speicher('sessionStorage'), speicher('localStorage')];
    const meldezeile = $('#meldezeile');
    let marke = document.body.dataset.marke;

    const melden = text => {
        meldezeile.textContent = text ?? '';
        meldezeile.hidden = !text;
    };

    // ---- Eingaben, die noch nicht gespeichert sind ----
    const bearbeitet = new Set();
    let verlaesst = false;
    const offeneEingaben = () => [...bearbeitet].some(f => f.isConnected);
    document.addEventListener('input', e => {
        if (e.target.form && $('#einzeln')?.contains(e.target)) {
            e.target.dataset.eigen = 'ja';
            bearbeitet.add(e.target.form);
        }
    });
    window.addEventListener('beforeunload', e => {
        if (!verlaesst && offeneEingaben()) {
            e.preventDefault();
        }
    });

    // ---- Seiten holen und Teile austauschen ----
    const holen = async (adresse, optionen) => {
        const antwort = await fetch(adresse, optionen);
        if (new URL(antwort.url).pathname === '/anmelden') {
            throw new Error('abgemeldet');
        }
        if (!antwort.ok) {
            throw new Error(String(antwort.status));
        }
        return new DOMParser().parseFromString(await antwort.text(), 'text/html');
    };

    const tauschen = (id, neu, immer) => {
        const [alt, frisch] = [document.getElementById(id), neu.getElementById(id)];
        if (!alt || !frisch) {
            return;
        }
        const gleich = 'stand' in alt.dataset ? alt.dataset.stand === frisch.dataset.stand : alt.outerHTML === frisch.outerHTML;
        if (gleich && !immer) {
            return;
        }
        const drin = alt.contains(document.activeElement) ? document.activeElement : null;
        if (!immer && id === 'einzeln' && (offeneEingaben() || drin?.matches('input, textarea, select') || $('.menue[open]', alt))) {
            $('#geaendert')?.removeAttribute('hidden');
            return;
        }
        // Sonst verschwände ein Knopf unter der Maus oder ein Menü, das gerade offen ist.
        if (!immer && id !== 'einzeln' && (alt.open || drin?.matches('button'))) {
            return;
        }
        const [hoehe, weite, ziel] = [alt.scrollTop, alt.scrollLeft, drin?.getAttribute('href')];
        if (!immer && alt.classList.contains('start')) {
            frisch.classList.add('start');
        }
        alt.replaceWith(document.adoptNode(frisch));
        frisch.scrollTop = immer && id === 'einzeln' ? 0 : hoehe;
        frisch.scrollLeft = weite;
        if (ziel) {
            [...frisch.querySelectorAll('a')].find(a => a.getAttribute('href') === ziel)?.focus({ preventScroll: true });
        }
    };

    const einsetzen = (neu, ganz) => {
        document.title = neu.title;
        tauschen('einzeln', neu, ganz);
        [...document.querySelectorAll('[data-live]')].forEach(teil => tauschen(teil.id, neu));
        tauschen('nachrichten', neu); // Steht nur noch da, wenn die Meldung drumherum nicht gerade getauscht wurde.
        neuesteNachricht();
        if (!ganz) {
            tauschen('zeituhr', neu);
        }
        uhrenMerken();
        neueAnsagen();
    };

    const neuesteNachricht = () => {
        const liste = $('#nachrichten');
        if (liste) {
            liste.scrollTop = liste.scrollHeight;
        }
    };

    /** Ein anderes Blatt derselben Meldung. Alle sind schon geladen, die Adresse merkt sich, welches vorn liegt. */
    const blattZeigen = link => {
        const einzeln = $('#einzeln');
        einzeln.dataset.reiter = link.dataset.reiter;
        einzeln.dataset.quelle = link.getAttribute('href');
        document.querySelectorAll('.blattreiter a').forEach(a => a === link ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current'));
        history.replaceState(null, '', link.href);
        neuesteNachricht();
    };

    const quelle = () => $('#einzeln')?.dataset.quelle ?? location.href;

    const oeffnen = async (adresse, merken) => {
        if (offeneEingaben() && !confirm('Deine Eingaben sind noch nicht gespeichert. Verwerfen?')) {
            return;
        }
        bearbeitet.clear();
        try {
            const neu = await holen(adresse);
            if (merken) {
                history.pushState(null, '', adresse);
            }
            einsetzen(neu, true);
            $('#einzeln h1')?.focus({ preventScroll: true });
            window.scrollTo(0, 0);
        } catch {
            location.href = adresse;
        }
    };
    window.addEventListener('popstate', () => $('#einzeln') ? oeffnen(location.href, false) : location.reload());

    // ---- Live: wartet beim Server, bis sich etwas ändert ----
    const pause = ms => new Promise(weiter => setTimeout(weiter, ms));
    const warten = async () => {
        for (;;) {
            try {
                const antwort = await fetch(`/live?marke=${encodeURIComponent(marke)}`, { cache: 'no-store' });
                if (new URL(antwort.url).pathname === '/anmelden') {
                    throw new Error('abgemeldet');
                }
                if (!antwort.ok) {
                    throw new Error(String(antwort.status));
                }
                const neue = await antwort.text();
                // Auch ohne Änderung: Wartezeiten und fällige Rückrufe wandern mit der Zeit.
                const von = quelle();
                const seite = await holen(von);
                if (von === quelle()) {
                    einsetzen(seite, false);
                }
                marke = neue;
                melden(null);
            } catch (fehler) {
                if (fehler.message === 'abgemeldet') {
                    melden('Du bist abgemeldet. Lade die Seite neu, um dich wieder anzumelden.');
                    return;
                }
                melden(fehler.message === '404' ? 'Diese Meldung gibt es nicht mehr.' : 'Keine Verbindung zum Server. Neue Meldungen erscheinen gerade nicht.');
                marke = ''; // Beim nächsten Mal sofort antworten lassen, nicht erst bei einer Änderung.
                await pause(5000);
            }
        }
    };

    // ---- Aussehen ----
    // Als Cookie, weil der Server die Seite schon richtig schicken soll. Sonst blitzte sie beim Laden falsch auf.
    const merken = (name, wert) => {
        document.cookie = `${name}=${wert}; path=/; max-age=${wert ? 31536000 : 0}; samesite=strict${location.protocol === 'https:' ? '; secure' : ''}`;
    };
    const farbwahl = $('#farben');
    if (farbwahl) {
        farbwahl.hidden = false;
        farbwahl.addEventListener('click', e => {
            const knopf = e.target.closest('button');
            if (!knopf) {
                return;
            }
            farbwahl.querySelectorAll('button').forEach(b => b.setAttribute('aria-pressed', String(b === knopf)));
            document.documentElement.toggleAttribute('data-farben', knopf.value !== '');
            if (knopf.value) {
                document.documentElement.dataset.farben = knopf.value;
            }
            merken('farben', knopf.value); // Leer löscht die Wahl, dann entscheidet wieder das Gerät.
            document.dispatchEvent(new Event('farben'));
        });
    }

    const leistenknopf = $('#leistenknopf');
    if (leistenknopf) {
        leistenknopf.hidden = false;
        leistenknopf.addEventListener('click', () => {
            const schmal = document.body.classList.toggle('enge-leiste');
            $('span', leistenknopf).textContent = leistenknopf.title = schmal ? 'Menü breit' : 'Menü schmal';
            merken('leiste', schmal ? 'schmal' : 'breit');
        });
    }

    // ---- Ton bei neuen Meldungen ----
    const tonknopf = $('#ton');
    let klang = null;
    let ton = dauerhaft.lesen('ton') !== 'aus';
    const tonZeigen = () => {
        tonknopf.hidden = false;
        tonknopf.textContent = ton ? 'Ton an' : 'Ton aus';
        tonknopf.setAttribute('aria-pressed', String(ton));
    };
    // Browser erlauben Töne erst, wenn auf der Seite einmal geklickt oder getippt wurde.
    const klangWecken = () => {
        klang ??= new AudioContext();
        if (klang.state === 'suspended') {
            klang.resume().catch(() => { });
        }
    };
    const toene = dringend => {
        if (!ton || !klang || klang.state !== 'running') {
            return;
        }
        (dringend ? [880, 660, 880, 660] : [660, 880]).forEach((hoehe, i) => {
            const [start, quelleTon, laut] = [klang.currentTime + i * 0.2, klang.createOscillator(), klang.createGain()];
            quelleTon.frequency.value = hoehe;
            laut.gain.setValueAtTime(0.0001, start);
            laut.gain.exponentialRampToValueAtTime(0.25, start + 0.02);
            laut.gain.exponentialRampToValueAtTime(0.0001, start + 0.18);
            quelleTon.connect(laut).connect(klang.destination);
            quelleTon.start(start);
            quelleTon.stop(start + 0.2);
        });
    };
    tonknopf.addEventListener('click', () => {
        ton = !ton;
        dauerhaft.setzen('ton', ton ? 'an' : 'aus');
        tonZeigen();
        klangWecken();
        toene(false);
    });
    ['pointerdown', 'keydown'].forEach(art => document.addEventListener(art, klangWecken, { once: true }));

    const neueAnsagen = () => {
        const jetzt = ($('#bereiche').dataset.neue || '').split(' ').filter(Boolean);
        const bekannt = sitzung.lesen('bekannt');
        sitzung.setzen('bekannt', jetzt.join(' '));
        const dazu = bekannt === null ? [] : jetzt.filter(id => !bekannt.split(' ').includes(id));
        if (dazu.length > 0) {
            toene(dazu.some(id => id.endsWith('!')));
        }
    };

    // ---- Uhr ----
    const beginn = new WeakMap();
    const uhrenMerken = () => document.querySelectorAll('[data-uhr]').forEach(u => {
        if (!beginn.has(u)) {
            beginn.set(u, performance.now());
        }
    });
    const zweistellig = zahl => String(zahl).padStart(2, '0');
    const zaehlen = () => document.querySelectorAll('[data-uhr]').forEach(u => {
        const ms = Number(u.dataset.uhr) + (u.dataset.laeuft ? performance.now() - (beginn.get(u) ?? performance.now()) : 0);
        const s = Math.floor(ms / 1000);
        const text = `${Math.floor(s / 3600)}:${zweistellig(Math.floor(s / 60) % 60)}:${zweistellig(s % 60)}`;
        if (u.textContent !== text) {
            u.textContent = text;
        }
        // Die Minuten im Formular laufen mit, bis jemand selbst etwas einträgt.
        const [feld, ausUhr] = [$('#abschluss [name=minuten]'), $('#abschluss [name=ausUhr]')];
        if ('felder' in u.dataset && feld && ausUhr && !feld.dataset.eigen) {
            const minuten = Math.min(1440, Math.round(ms / 60000));
            const wert = minuten > 0 ? String(minuten) : '';
            if (feld.value !== wert || ausUhr.value !== wert) {
                feld.value = ausUhr.value = wert;
            }
        }
    });

    /** Schickt ein Formular ab, ohne dass angefangene Notizen daneben verloren gehen. */
    const still = async (formular, knopf) => {
        try {
            einsetzen(await holen(formular.action, { method: 'POST', body: new FormData(formular, knopf), keepalive: true }), false);
        } catch {
            melden('Das hat nicht geklappt. Bitte die Seite neu laden.');
        }
    };

    // ---- Suche ----
    const fenster = $('#suchfenster');
    const suchen = () => {
        if (!fenster) {
            $('.suche input[type=search]').focus();
            return;
        }
        if (!fenster.open) {
            fenster.showModal();
        }
        $('input[type=search]', fenster).select();
    };
    if (fenster) {
        const formular = $('form', fenster);
        let [laufend, uhrzeit] = [0, 0];
        const fragen = async () => {
            const nummer = ++laufend;
            try {
                const neu = await holen(formular.action, { method: 'POST', body: new FormData(formular) });
                if (nummer === laufend) {
                    $('#treffer').replaceWith(document.adoptNode(neu.getElementById('treffer')));
                }
            } catch {
                if (nummer === laufend) {
                    $('#treffer').textContent = 'Die Suche ist gerade nicht erreichbar.';
                }
            }
        };
        formular.addEventListener('input', () => {
            clearTimeout(uhrzeit);
            uhrzeit = setTimeout(fragen, 150);
        });
        formular.addEventListener('submit', async e => {
            e.preventDefault();
            clearTimeout(uhrzeit);
            await fragen();
            $('#treffer a')?.click();
        });
        fenster.addEventListener('keydown', e => {
            if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') {
                return;
            }
            e.preventDefault();
            const stellen = [$('input[type=search]', fenster), ...fenster.querySelectorAll('#treffer a')];
            const jetzt = Math.max(0, stellen.indexOf(document.activeElement));
            stellen[(jetzt + (e.key === 'ArrowDown' ? 1 : stellen.length - 1)) % stellen.length].focus();
        });
        // Ein Klick neben das Fenster schließt es.
        fenster.addEventListener('click', e => e.target === fenster && fenster.close());
    }
    document.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k') {
            e.preventDefault();
            suchen();
        }
    });

    // ---- Aufklappende Menüs ----
    // Wo schon etwas eingetippt ist, bleibt es offen, etwa beim Nachlesen rechts während der Notiz.
    const angefangen = menue => [...bearbeitet].some(f => menue.contains(f));
    const menuesSchliessen = ausser => document.querySelectorAll('details.menue[open]').forEach(m => {
        if (!ausser || !m.contains(ausser) && !angefangen(m)) {
            m.open = false;
        }
    });
    document.addEventListener('click', e => {
        menuesSchliessen(e.target);
        if (e.target.closest('.menue a[data-extern]')) {
            menuesSchliessen(null);
        }
    });
    document.addEventListener('keydown', e => {
        const offen = e.key === 'Escape' && document.activeElement?.closest('details.menue[open]');
        if (offen) {
            offen.open = false;
            $('summary', offen).focus();
        }
    });

    // "Erledigt" soll man anklicken und gleich losschreiben können. Das Ereignis steigt nicht auf, deshalb schon beim Einfangen.
    document.addEventListener('toggle', e => {
        if (e.target.open && e.target.matches('.abschliessen')) {
            $('#notiz').focus({ preventScroll: true });
        }
    }, true);

    // ---- Textbausteine ----
    document.addEventListener('click', e => {
        const knopf = e.target.closest('[data-einfuegen]');
        if (!knopf) {
            return;
        }
        const auswahl = knopf.closest('details');
        const feld = document.getElementById(knopf.dataset.ziel) ?? $('textarea', auswahl.closest('.textfeld'));
        const text = knopf.dataset.einfuegen;
        const bisher = feld.value.trimEnd();
        const neu = bisher ? `${bisher}\n${text}` : text;
        if (neu.length > feld.maxLength) {
            melden(`Das passt nicht mehr hinein, erlaubt sind ${feld.maxLength} Zeichen.`);
            setTimeout(() => melden(null), 5000);
            return;
        }
        feld.value = neu;
        feld.dispatchEvent(new Event('input', { bubbles: true }));
        if (knopf.dataset.ziel) {
            feld.closest('.menue').open = true;
        } else {
            auswahl.open = false;
        }
        feld.focus();
    });
    document.addEventListener('click', e => {
        const knopf = e.target.closest('[data-menue]');
        if (knopf) {
            document.getElementById(knopf.dataset.menue).closest('.menue').open = true;
        }
    });

    // ---- Angefangene Notizen und Rückfragen überstehen die anderen Formulare ----
    const entwurfMitnehmen = () => {
        const felder = ['abschluss', 'rueckfrage'].filter(id => bearbeitet.delete(document.getElementById(id)))
            .flatMap(id => [...document.getElementById(id).querySelectorAll('[data-eigen=ja]')].map(f => [id, f.name, f.value]));
        if (felder.length > 0) {
            sitzung.setzen('entwurf', JSON.stringify({ quelle: quelle(), felder }));
        }
    };
    const entwurfEinsetzen = () => {
        const entwurf = $('#einzeln') && JSON.parse(sitzung.lesen('entwurf') || 'null');
        if (!entwurf) {
            return;
        }
        sitzung.setzen('entwurf', '');
        if (entwurf.quelle.split('?')[0] === quelle().split('?')[0]) {
            entwurf.felder.forEach(([id, name, wert]) => {
                const feld = $(`#${id} [name="${name}"]:not([type=hidden])`);
                if (feld) {
                    feld.value = wert;
                    feld.dispatchEvent(new Event('input', { bubbles: true }));
                    for (let auf = feld.closest('details'); auf; auf = auf.parentElement.closest('details')) {
                        auf.open = true; // Sonst wäre der Entwurf da, aber nicht zu sehen.
                    }
                }
            });
        }
    };

    // ---- Klicks und Formulare ----
    document.addEventListener('click', e => {
        const link = e.target.closest('a');
        if (!link || e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) {
            return;
        }
        if ('suche' in link.dataset) {
            e.preventDefault();
            suchen();
        } else if (link.dataset.reiter) {
            e.preventDefault();
            blattZeigen(link);
        } else if ('oeffnen' in link.dataset && $('#einzeln')) {
            e.preventDefault();
            fenster?.close();
            oeffnen(link.href, true);
        } else if (link.closest('#geaendert')) {
            entwurfMitnehmen();
        } else if ('extern' in link.dataset) {
            // Telefon und AnyDesk öffnen ihr eigenes Programm, die Seite bleibt stehen.
            verlaesst = true;
            setTimeout(() => { verlaesst = false; }, 1000);
            const start = $('#uhr-starten');
            if (start) {
                still(start, $('button', start));
            }
        }
    });
    document.addEventListener('submit', e => {
        if (e.defaultPrevented) {
            return;
        }
        if ('still' in e.target.dataset) {
            e.preventDefault();
            still(e.target, e.submitter);
        } else {
            bearbeitet.delete(e.target);
            entwurfMitnehmen();
        }
    });
    // ---- Auswahllisten zum Filtern wirken sofort, ohne Skript gibt es den Knopf ----
    document.querySelectorAll('form[data-sofort]').forEach(f => {
        $('button', f).hidden = true;
        f.addEventListener('change', () => f.requestSubmit());
    });
    const bereiche = $('#bereiche');
    const hier = $('[aria-current]', bereiche);
    if (hier) {
        bereiche.scrollLeft = hier.offsetLeft - (bereiche.clientWidth - hier.offsetWidth) / 2;
    }
    entwurfEinsetzen();
    neuesteNachricht();

    tonZeigen();
    uhrenMerken();
    neueAnsagen();
    zaehlen();
    setInterval(zaehlen, 1000);
    warten();
})();
