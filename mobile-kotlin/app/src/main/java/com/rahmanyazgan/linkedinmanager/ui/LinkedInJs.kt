package com.rahmanyazgan.linkedinmanager.ui

object LinkedInJs {
    const val SENT_PAGE_URL = "https://www.linkedin.com/mynetwork/invitation-manager/sent/"

    const val CLICK_PENDING = """
        (() => {
            const norm = s => (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\u0131/g, 'i').toLowerCase().trim();
            const roots = [document];
            for (const f of document.querySelectorAll('iframe')) { try { if (f.contentDocument) roots.push(f.contentDocument); } catch (e) {} }
            for (const r of roots) {
                const scope = r.querySelector('main') || r.body || r;
                const els = Array.from(scope.querySelectorAll('button, a, [role="button"]'));
                const btn = els.find(b => {
                    if (b.closest('.artdeco-modal, [role="dialog"], [role="alertdialog"], dialog')) return false;
                    const rect = b.getBoundingClientRect();
                    if (rect.width < 16 || rect.height < 16) return false;
                    const aria = norm(b.getAttribute('aria-label'));
                    const txt = norm(b.innerText || b.textContent);
                    const matchTxt = txt.length > 0 && txt.length <= 50 &&
                        (/\bbeklemede\b|\bpending\b|^geri\s*al${'$'}|^geri\s*cek${'$'}|^withdraw${'$'}/.test(txt));
                    const matchAria = /bekleyen|beklemede|pending|withdraw|geri\s*al|geri\s*cek/.test(aria) &&
                        !/iptal|cancel/.test(aria);
                    return matchTxt || matchAria;
                });
                if (btn) {
                    btn.scrollIntoView({ block: 'center' });
                    btn.click();
                    return 'clicked';
                }
            }
            return 'not_found';
        })();
    """

    const val HAS_PENDING_BUTTON = """
        (() => {
            const norm = s => (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\u0131/g, 'i').toLowerCase().trim();
            const roots = [document];
            for (const f of document.querySelectorAll('iframe')) { try { if (f.contentDocument) roots.push(f.contentDocument); } catch (e) {} }
            for (const r of roots) {
                const scope = r.querySelector('main') || r.body || r;
                const els = Array.from(scope.querySelectorAll('button, a, [role="button"]'));
                const found = els.some(b => {
                    if (b.closest('.artdeco-modal, [role="dialog"], [role="alertdialog"], dialog')) return false;
                    const rect = b.getBoundingClientRect();
                    if (rect.width < 16 || rect.height < 16) return false;
                    const aria = norm(b.getAttribute('aria-label'));
                    const txt = norm(b.innerText || b.textContent);
                    return (txt.length > 0 && txt.length <= 50 && /\bbeklemede\b|\bpending\b/.test(txt)) ||
                           (/bekleyen|beklemede|pending/.test(aria) && !/iptal|cancel/.test(aria));
                });
                if (found) return 'pending';
            }
            return 'not_pending';
        })();
    """

    // Traverses main document, same-origin iframes (e.g. LinkedIn interop-iframe), and open shadow roots.
    private const val SENT_PAGE_HELPERS = """
        const normTxt = s => (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\u0131/g, 'i').toLowerCase().trim();
        const normSlug = h => { try { h = decodeURIComponent(h); } catch (e) {} const m = (h || '').match(/\/in\/([^\/?#]+)/i); return m ? m[1].trim().toLowerCase() : ''; };
        const getRoots = () => {
            const roots = [], seen = new Set();
            const walk = r => {
                if (!r || seen.has(r)) return;
                seen.add(r); roots.push(r);
                for (const el of r.querySelectorAll('*')) {
                    if (el.shadowRoot) walk(el.shadowRoot);
                    if (el.tagName === 'IFRAME') { try { if (el.contentDocument) walk(el.contentDocument); } catch (e) {} }
                }
            };
            walk(document);
            return roots;
        };
        const isWd = b => {
            if (!b || b.closest('.artdeco-modal, [role="dialog"], [role="alertdialog"], dialog')) return false;
            const t = normTxt(b.innerText || b.textContent);
            const a = normTxt(b.getAttribute('aria-label'));
            return (t.length > 0 && t.length <= 35 && /^(withdraw|geri\s*cek|geri\s*al)${'$'}/.test(t)) ||
                   /withdraw|geri\s*cek|geri\s*al/.test(a);
        };
        const getCards = () => {
            const list = [], seenKeys = new Set();
            for (const r of getRoots()) {
                const rawBtns = Array.from(r.querySelectorAll('button, [role="button"], a')).filter(isWd);
                const btns = rawBtns.filter(b => !rawBtns.some(other => other !== b && b.contains(other)));
                for (const btn of btns) {
                    let card = null, slug = '';
                    for (let el = btn.parentElement, i = 0; el && el.tagName !== 'BODY' && el.tagName !== 'HTML' && i < 20; el = el.parentElement, i++) {
                        const slugs = new Set(Array.from(el.querySelectorAll('a[href]')).map(a => normSlug(a.getAttribute('href'))).filter(Boolean));
                        if (slugs.size === 1) { card = el; slug = [...slugs][0]; break; }
                        if (slugs.size > 1) break;
                    }
                    if (!card) {
                        card = btn.closest('li, [role="listitem"]');
                        if (!card) {
                            for (let el = btn.parentElement, i = 0; el && el.tagName !== 'BODY' && i < 12; el = el.parentElement, i++) {
                                const lines = (el.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
                                const wdCount = Array.from(el.querySelectorAll('button, [role="button"], a')).filter(isWd).length;
                                if (wdCount > 1) break;
                                if (lines.length >= 2) { card = el; break; }
                            }
                        }
                    }
                    if (!card) continue;
                    const lines = (card.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
                    const btnTxt = normTxt(btn.innerText || btn.textContent);
                    const nameFromLink = slug ? Array.from(card.querySelectorAll('a[href]'))
                        .filter(a => normSlug(a.getAttribute('href')) === slug)
                        .map(a => (a.innerText || '').split('\n').map(s => s.trim()).find(Boolean) || '')
                        .find(Boolean) : '';
                    const name = nameFromLink || lines.find(l => normTxt(l) !== btnTxt && !/^(withdraw|geri\s*cek|geri\s*al)${'$'}/.test(normTxt(l))) || slug;
                    const sent = lines.find(l => /sent|ago|gonderil|once|bugun|dun|today|yesterday/.test(normTxt(l)) && l !== name) || '';
                    const img = Array.from(card.querySelectorAll('img')).find(i => {
                        const s = i.src || '';
                        return s.includes('media.licdn.com/dms/image') && !s.includes('company-logo') && !s.includes('background');
                    });
                    const photo = img ? img.src : '';
                    const key = slug || ('name:' + normTxt(name));
                    if (!key || seenKeys.has(key)) continue;
                    seenKeys.add(key);
                    list.push({ slug, name, sent, photo, el: card, btn });
                }
            }
            return list;
        };
    """

    const val CONFIRM_WITHDRAW_MODAL = "(() => {" + SENT_PAGE_HELPERS + """
        for (const r of getRoots()) {
            const modals = Array.from(r.querySelectorAll('.artdeco-modal, [role="dialog"], [role="alertdialog"], dialog, [data-test-modal]'));
            for (const modal of modals) {
                const btns = Array.from(modal.querySelectorAll('button, a, [role="button"]')).filter(b => {
                    const rect = b.getBoundingClientRect();
                    return rect.width > 10 && rect.height > 10;
                });
                const confirmBtn = btns.find(b => {
                    const t = normTxt(b.innerText || b.textContent);
                    const a = normTxt(b.getAttribute('aria-label'));
                    const s = t + ' ' + a;
                    return ((s.includes('geri al') || s.includes('geri cek')) && !t.includes('iptal')) ||
                           (s.includes('withdraw') && !t.includes('cancel'));
                });
                if (confirmBtn) { confirmBtn.click(); return 'confirmed'; }
            }
        }
        return 'no_modal';
    })();"""

    const val SCRAPE_SENT = "(() => {" + SENT_PAGE_HELPERS + """
        return JSON.stringify(getCards().map(c => ({ slug: c.slug, name: c.name, sent: c.sent, photo: c.photo })));
    })();"""

    const val LOAD_MORE_SENT = "(() => {" + SENT_PAGE_HELPERS + """
        let clicked = false;
        for (const r of getRoots()) {
            try { if (r.defaultView) r.defaultView.scrollTo(0, r.body ? r.body.scrollHeight : 999999); } catch (e) {}
            if (r.scrollingElement) r.scrollingElement.scrollTop = r.scrollingElement.scrollHeight;
            for (const e of r.querySelectorAll('main, .scaffold-layout__main, .scaffold-finite-scroll, [role="main"], div')) {
                if (e.scrollHeight > e.clientHeight + 80) e.scrollTop = e.scrollHeight;
            }
            const btn = Array.from(r.querySelectorAll('button, [role="button"]')).find(b => {
                if (b.disabled || b.closest('.artdeco-modal, [role="dialog"]')) return false;
                const t = normTxt(b.innerText || b.textContent);
                const a = normTxt(b.getAttribute('aria-label'));
                return /^(show more|load more|show more results|daha fazla goster|daha fazla yukle|daha fazla sonuc goster)${'$'}/.test(t) || a === 'next' || a === 'sonraki';
            });
            if (btn) { btn.click(); clicked = true; }
        }
        return clicked ? 'clicked' : 'scrolled';
    })();"""

    /** `__SLUG__` and `__NAME__` must be replaced with JSON-quoted strings. */
    const val WITHDRAW_ON_SENT_PAGE = "(() => {" + SENT_PAGE_HELPERS + """
        const targetSlug = __SLUG__, targetName = normTxt(__NAME__);
        const card = getCards().find(c => (targetSlug && c.slug === targetSlug) || (targetName && normTxt(c.name) === targetName));
        if (!card) return 'not_found';
        card.btn.scrollIntoView({ block: 'center' });
        card.btn.click();
        return 'clicked';
    })();"""

    const val EXTRACT_PROFILE = """
        (() => {
            const topCard = document.querySelector('main section') || document.querySelector('main');
            let photo = '';
            if (topCard) {
                const imgs = Array.from(topCard.querySelectorAll('img'));
                let bestScore = -1;
                for (const img of imgs) {
                    const src = img.src || '';
                    const cls = (img.className || '').toString();
                    if (!src.includes('media.licdn.com/dms/image')) continue;
                    if (src.includes('profile-displaybackgroundimage') || src.includes('company-logo')) continue;
                    const isProfile = src.includes('profile-displayphoto') || src.includes('profile-framedphoto') ||
                                      cls.includes('pv-top-card-profile-picture');
                    if (!isProfile && !cls.includes('EntityPhoto')) continue;
                    const r = img.getBoundingClientRect();
                    const w = r.width || img.naturalWidth || 0;
                    const h = r.height || img.naturalHeight || 0;
                    if (w < 64 || h < 64 || Math.abs(w - h) > Math.max(w, h) * 0.25) continue;
                    const score = (isProfile ? 1000 : 0) + Math.min(w, h);
                    if (score > bestScore) { bestScore = score; photo = src; }
                }
            }

            const lines = (topCard ? topCard.innerText || '' : '')
                .split(/\r?\n/).map(s => s.trim()).filter(Boolean);

            let location = '';
            const contactLink = topCard ? (topCard.querySelector('a[href*="contact-info"]') ||
                Array.from(topCard.querySelectorAll('a')).find(a => /İletişim bilgileri|Contact info/i.test(a.innerText || ''))) : null;
            if (contactLink) {
                let el = contactLink.parentElement;
                for (let step = 0; step < 3 && el; step++, el = el.parentElement) {
                    const cleaned = (el.innerText || '').replace(/·?\s*(İletişim bilgileri|Contact info)/gi, '').trim();
                    if (cleaned && cleaned.length < 100 && !/\n/.test(cleaned)) {
                        location = cleaned;
                        break;
                    }
                }
            }
            if (!location) {
                const ciIdx = lines.findIndex(l => /İletişim bilgileri|Contact info/i.test(l));
                if (ciIdx >= 0) {
                    const before = lines[ciIdx].replace(/·?\s*(İletişim bilgileri|Contact info)/gi, '').trim();
                    if (before && before.length < 100) location = before;
                    else if (ciIdx > 0 && lines[ciIdx - 1].length < 100) location = lines[ciIdx - 1];
                }
            }

            let headline = '';
            const hEl = topCard ? (topCard.querySelector('h1') || topCard.querySelector('h2')) : null;
            const nameText = hEl ? (hEl.innerText || '').trim().toLowerCase() : '';
            let startIdx = 0;
            if (nameText) {
                const found = lines.findIndex(l => l.toLowerCase().includes(nameText));
                if (found >= 0) startIdx = found + 1;
            }
            for (let i = startIdx; i < Math.min(lines.length, startIdx + 6); i++) {
                const line = lines[i];
                if (line.length < 3 || line.length > 220) continue;
                if (/^(·|\d+\.|1st|2nd|3rd|he\/him|she\/her|they\/them|doğrulandı|verified)$/i.test(line)) continue;
                if (location && line === location) continue;
                if (/İletişim bilgileri|Contact info|bağlantı|connection|takipçi|follower|Mesaj gönder|Message|Takip|Follow/i.test(line)) continue;
                headline = line;
                break;
            }

            let notConnected = false;
            if (topCard) {
                const buttons = Array.from(topCard.querySelectorAll('button, a'));
                const hasConnectBtn = buttons.some(b => {
                    const txt = (b.innerText || '').trim().toLowerCase();
                    return txt === 'bağlantı kur' || txt === 'connect';
                });
                const topText = (topCard.innerText || '').slice(0, 350);
                const isFirstDegree = /·\s*(1\.|1st)\b/i.test(topText);
                const isSecondOrThird = /·\s*(2\.|2nd|3\.|3rd)\b/i.test(topText);
                notConnected = !isFirstDegree && hasConnectBtn && isSecondOrThird;
            }

            return JSON.stringify({ photo, location, headline, notConnected });
        })();
    """

    const val CLICK_MORE = """
        (() => {
            const root = document.querySelector('main') || document;
            const buttons = Array.from(root.querySelectorAll('button'));
            const moreBtn = buttons.find(b => {
                const aria = (b.getAttribute('aria-label') || '').toLowerCase();
                const txt = (b.innerText || '').trim().toLowerCase();
                const hasOverflow = !!b.querySelector('svg[data-test-icon*="overflow"], use[href*="overflow"]');
                return aria.includes('more actions') || aria.includes('daha fazla') || aria.includes('diğer') ||
                       txt === 'more' || txt === 'daha fazla' || txt === '…' || txt === '...' || hasOverflow;
            });
            if (!moreBtn) return 'not_found';
            moreBtn.click();
            return 'clicked';
        })();
    """

    const val CLICK_REMOVE = """
        (() => {
            const candidates = Array.from(document.querySelectorAll(
                '.artdeco-dropdown__content [role="button"], .artdeco-dropdown__content button, .artdeco-dropdown__content li, [role="menu"] [role="menuitem"], main [role="button"], main button, div[role="button"]'
            ));
            const removeEl = candidates.find(el => {
                const aria = (el.getAttribute('aria-label') || '').toLowerCase();
                const txt = (el.innerText || '').trim().toLowerCase();
                return aria.includes('remove connection') || aria.includes('bağlantıyı kaldır') ||
                       txt.includes('remove connection') || txt.includes('bağlantıyı kaldır') || txt.includes('bağlantıyı sil');
            });
            if (!removeEl) return 'not_found';
            const clickable = removeEl.closest('[role="button"], button, [role="menuitem"]') || removeEl;
            clickable.click();
            return 'clicked';
        })();
    """

    const val CONFIRM_MODAL = """
        (() => {
            const modal = document.querySelector('.artdeco-modal, [role="dialog"]');
            if (!modal) return 'no_modal';
            const btns = Array.from(modal.querySelectorAll('button'));
            const confirmBtn = btns.find(b => {
                const txt = (b.innerText || '').trim().toLowerCase();
                return txt === 'bağlantıyı kaldır' || txt === 'remove connection' ||
                       txt === 'remove' || txt === 'kaldır' || txt === 'sil' || txt === 'evet' ||
                       (txt.includes('kaldır') && !txt.includes('iptal')) ||
                       (txt.includes('remove') && !txt.includes('cancel'));
            });
            if (!confirmBtn) return 'no_confirm_btn';
            confirmBtn.click();
            return 'confirmed';
        })();
    """
}
