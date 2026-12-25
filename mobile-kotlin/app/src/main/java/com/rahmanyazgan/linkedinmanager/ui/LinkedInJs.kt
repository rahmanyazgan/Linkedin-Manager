package com.rahmanyazgan.linkedinmanager.ui

object LinkedInJs {
    const val EXTRACT_PROFILE = """
        (() => {
            const imgs = Array.from(document.querySelectorAll('img'));
            let photo = '';
            for (const img of imgs) {
                const src = img.src || '';
                const cls = (img.className || '').toString();
                if (src.includes('media.licdn.com/dms/image') &&
                    (src.includes('profile-displayphoto') || cls.includes('pv-top-card-profile-picture') || cls.includes('EntityPhoto'))) {
                    photo = src;
                    break;
                }
            }

            const topCard = document.querySelector('main section') || document.querySelector('main') || document.body;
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
