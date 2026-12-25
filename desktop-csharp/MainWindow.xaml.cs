using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LinkedInManager.Models;
using LinkedInManager.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace LinkedInManager;

public partial class MainWindow : Window
{
    private const int MaxUndoEntries = 20;

    private static readonly object LogLock = new();
    private static readonly SolidColorBrush ActiveTabBrush = FreezeBrush("#0A66C2");
    private static readonly SolidColorBrush RemovedTabBrush = FreezeBrush("#6D28D9");
    private static readonly SolidColorBrush IdleTabBgBrush = FreezeBrush("#E5E7EB");
    private static readonly SolidColorBrush IdleTabFgBrush = FreezeBrush("#374151");
    private static readonly SolidColorBrush DangerActiveBrush = FreezeBrush("#B91C1C");
    private static readonly SolidColorBrush RemoveQueueIdleBrush = FreezeBrush("#991B1B");
    private static readonly SolidColorBrush LazyPhotoIdleBrush = FreezeBrush("#7C3AED");

    private readonly string _cacheDir = AvatarCacheService.TempCacheDir;
    private readonly CancellationTokenSource _closingCts = new();
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly HashSet<string> _avatarLoadingKeys = new();
    private readonly LinkedList<UndoEntry> _undoStack = new();

    private List<ConnectionItem> _allItems = new();
    private List<ConnectionItem> _filteredItems = new();
    private List<InvitationItem> _allInvitations = new();
    private List<InvitationItem> _filteredInvitations = new();
    private DatabaseService? _db;
    private string _dataDir = "";
    private string _webProfileDir = "";
    private bool _isInitializing = true;
    private bool _isUndoing;
    private bool _avatarIndexReady;
    private bool _webReady;
    private bool _showingRemovedTab;
    private bool _showingInvitationsTab;
    private object? _pressedStatCard;
    private ConnectionItem? _activePreviewItem;
    private InvitationItem? _activeInvitation;
    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _lazyScanCts;
    private CancellationTokenSource? _removeQueueCts;
    private CancellationTokenSource? _withdrawQueueCts;
    private TaskCompletionSource<bool>? _navTcs;

    private const string ClickPendingButtonJs = @"(() => {
        const norm = s => (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\u0131/g, 'i').toLowerCase().trim();
        const roots = [document];
        for (const f of document.querySelectorAll('iframe')) { try { if (f.contentDocument) roots.push(f.contentDocument); } catch (e) {} }
        for (const r of roots) {
            const scope = r.querySelector('main') || r.body || r;
            const els = Array.from(scope.querySelectorAll('button, a, [role=""button""]'));
            const btn = els.find(b => {
                if (b.closest('.artdeco-modal, [role=""dialog""], [role=""alertdialog""], dialog')) return false;
                const rect = b.getBoundingClientRect();
                if (rect.width < 16 || rect.height < 16) return false;
                const aria = norm(b.getAttribute('aria-label'));
                const txt = norm(b.innerText || b.textContent);
                const matchTxt = txt.length > 0 && txt.length <= 50 &&
                    (/\bbeklemede\b|\bpending\b|^geri\s*al$|^geri\s*cek$|^withdraw$/.test(txt));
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
    })();";

    private const string HasPendingButtonJs = @"(() => {
        const norm = s => (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\u0131/g, 'i').toLowerCase().trim();
        const roots = [document];
        for (const f of document.querySelectorAll('iframe')) { try { if (f.contentDocument) roots.push(f.contentDocument); } catch (e) {} }
        for (const r of roots) {
            const scope = r.querySelector('main') || r.body || r;
            const els = Array.from(scope.querySelectorAll('button, a, [role=""button""]'));
            const found = els.some(b => {
                if (b.closest('.artdeco-modal, [role=""dialog""], [role=""alertdialog""], dialog')) return false;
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
    })();";

    private const string SentPageUrl = "https://www.linkedin.com/mynetwork/invitation-manager/sent/";

    // Traverses main document, same-origin iframes (e.g. LinkedIn interop-iframe), and open shadow roots.
    private const string SentPageHelpersJs = @"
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
            if (!b || b.closest('.artdeco-modal, [role=""dialog""], [role=""alertdialog""], dialog')) return false;
            const t = normTxt(b.innerText || b.textContent);
            const a = normTxt(b.getAttribute('aria-label'));
            return (t.length > 0 && t.length <= 35 && /^(withdraw|geri\s*cek|geri\s*al)$/.test(t)) ||
                   /withdraw|geri\s*cek|geri\s*al/.test(a);
        };
        const getCards = () => {
            const list = [], seenKeys = new Set();
            for (const r of getRoots()) {
                const rawBtns = Array.from(r.querySelectorAll('button, [role=""button""], a')).filter(isWd);
                const btns = rawBtns.filter(b => !rawBtns.some(other => other !== b && b.contains(other)));
                for (const btn of btns) {
                    let card = null, slug = '';
                    for (let el = btn.parentElement, i = 0; el && el.tagName !== 'BODY' && el.tagName !== 'HTML' && i < 20; el = el.parentElement, i++) {
                        const slugs = new Set(Array.from(el.querySelectorAll('a[href]')).map(a => normSlug(a.getAttribute('href'))).filter(Boolean));
                        if (slugs.size === 1) { card = el; slug = [...slugs][0]; break; }
                        if (slugs.size > 1) break;
                    }
                    if (!card) {
                        card = btn.closest('li, [role=""listitem""]');
                        if (!card) {
                            for (let el = btn.parentElement, i = 0; el && el.tagName !== 'BODY' && i < 12; el = el.parentElement, i++) {
                                const lines = (el.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
                                const wdCount = Array.from(el.querySelectorAll('button, [role=""button""], a')).filter(isWd).length;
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
                    const name = nameFromLink || lines.find(l => normTxt(l) !== btnTxt && !/^(withdraw|geri\s*cek|geri\s*al)$/.test(normTxt(l))) || slug;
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
        };";

    private const string ConfirmWithdrawModalJs = "(() => {" + SentPageHelpersJs + @"
        for (const r of getRoots()) {
            const modals = Array.from(r.querySelectorAll('.artdeco-modal, [role=""dialog""], [role=""alertdialog""], dialog, [data-test-modal]'));
            for (const modal of modals) {
                const btns = Array.from(modal.querySelectorAll('button, a, [role=""button""]')).filter(b => {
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
    })();";

    private const string ScrapeSentJs = "(() => {" + SentPageHelpersJs + @"
        return JSON.stringify(getCards().map(c => ({ slug: c.slug, name: c.name, sent: c.sent, photo: c.photo })));
    })();";

    private const string LoadMoreSentJs = "(() => {" + SentPageHelpersJs + @"
        let clicked = false;
        for (const r of getRoots()) {
            try { if (r.defaultView) r.defaultView.scrollTo(0, r.body ? r.body.scrollHeight : 999999); } catch (e) {}
            if (r.scrollingElement) r.scrollingElement.scrollTop = r.scrollingElement.scrollHeight;
            for (const e of r.querySelectorAll('main, .scaffold-layout__main, .scaffold-finite-scroll, [role=""main""], div')) {
                if (e.scrollHeight > e.clientHeight + 80) e.scrollTop = e.scrollHeight;
            }
            const btn = Array.from(r.querySelectorAll('button, [role=""button""]')).find(b => {
                if (b.disabled || b.closest('.artdeco-modal, [role=""dialog""]')) return false;
                const t = normTxt(b.innerText || b.textContent);
                const a = normTxt(b.getAttribute('aria-label'));
                return /^(show more|load more|show more results|daha fazla goster|daha fazla yukle|daha fazla sonuc goster)$/.test(t) || a === 'next' || a === 'sonraki';
            });
            if (btn) { btn.click(); clicked = true; }
        }
        return clicked ? 'clicked' : 'scrolled';
    })();";

    private const string WithdrawOnSentPageJs = "(() => {" + SentPageHelpersJs + @"
        const targetSlug = __SLUG__, targetName = normTxt(__NAME__);
        const card = getCards().find(c => (targetSlug && c.slug === targetSlug) || (targetName && normTxt(c.name) === targetName));
        if (!card) return 'not_found';
        card.btn.scrollIntoView({ block: 'center' });
        card.btn.click();
        return 'clicked';
    })();";

    private CancellationTokenSource? _invSyncCts;

    private readonly record struct FilterSnapshot(
        bool ShowingRemovedTab,
        int StatusIndex,
        int YearIndex,
        string Year,
        int GroupIndex,
        string Group,
        int LocationIndex,
        string Location,
        int InteractionIndex,
        string Query);

    private readonly record struct FilterResult(
        List<ConnectionItem> Filtered,
        int Active,
        int Removed,
        int Keep,
        int Review,
        int Remove);

    private readonly record struct ItemSnapshot(
        ConnectionItem Item,
        ConnectionStatus Status,
        string Group,
        string Note,
        string RemovedAt);

    private readonly record struct UndoEntry(
        string Description,
        List<ItemSnapshot> Snapshots,
        bool AffectsGroups);

    private const string ExtractProfileJs = @"(() => {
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
        let location = '';
        let headline = '';
        let notConnected = false;

        if (topCard) {
            const contactRe = /·?\s*(İletişim bilgileri|Contact info)/gi;
            const lines = (topCard.innerText || '')
                .split(/\r?\n/)
                .map(s => s.trim())
                .filter(Boolean);

            const links = Array.from(topCard.querySelectorAll('a'));
            const contactLink = topCard.querySelector('a[href*=""contact-info""]')
                || links.find(a => /^(iletişim bilgileri|contact info)$/i.test((a.innerText || '').trim()));
            if (contactLink) {
                let el = contactLink.parentElement;
                for (let depth = 0; depth < 3 && el && el !== topCard; depth++, el = el.parentElement) {
                    const rawCandidate = (el.innerText || '').replace(contactRe, '').trim();
                    if (!rawCandidate || rawCandidate.includes('\n')) continue;
                    const candidate = rawCandidate.replace(/^[·•,\s]+|[·•,\s]+$/g, '').trim();
                    if (candidate.length >= 2 && candidate.length < 100) {
                        location = candidate;
                        break;
                    }
                }
            }

            if (!location) {
                const ciIdx = lines.findIndex(l => /(iletişim bilgileri|contact info)/i.test(l));
                if (ciIdx >= 0) {
                    const beforeDot = lines[ciIdx].replace(contactRe, '').split('·')[0].trim();
                    if (beforeDot.length >= 2 && beforeDot.length < 100) {
                        location = beforeDot;
                    } else if (ciIdx > 0 && lines[ciIdx - 1].length >= 2 && lines[ciIdx - 1].length < 100) {
                        location = lines[ciIdx - 1].replace(/^[·•,\s]+|[·•,\s]+$/g, '').trim();
                    }
                }
            }

            const nameEl = topCard.querySelector('h1') || topCard.querySelector('h2');
            const nameText = nameEl ? (nameEl.innerText || '').trim() : '';
            let nameIdx = nameText
                ? lines.findIndex(l => l === nameText || l.includes(nameText))
                : 0;
            if (nameIdx < 0) nameIdx = 0;

            const skipMetaRe = /^(·|•|·?\s*\d+\.|·?\s*(1st|2nd|3rd)|\(?he\/him\)?|\(?she\/her\)?|\(?they\/them\)?|doğrulandı|verified)$/i;
            const skipNoiseRe = /(iletişim bilgileri|contact info|bağlantı|connection|takipçi|follower|mesaj gönder|\bmessage\b|\btakip\b|\bfollow\b|^bağlantı kur$|^connect$|^daha fazla$|^more$)/i;
            const locLower = location.toLowerCase();

            for (let i = nameIdx + 1; i <= Math.min(lines.length - 1, nameIdx + 5); i++) {
                const line = lines[i];
                if (line.length <= 4 || line.length > 220) continue;
                if (skipMetaRe.test(line)) continue;
                if (locLower && (line.toLowerCase() === locLower || line.toLowerCase().startsWith(locLower + ' ·'))) continue;
                if (skipNoiseRe.test(line)) continue;
                headline = line;
                break;
            }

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

        return JSON.stringify({
            photo: photo,
            location: location,
            headline: headline,
            notConnected: notConnected
        });
    })();";

    private const string ClickMoreButtonJs = @"(() => {
        const root = document.querySelector('main') || document;
        const buttons = Array.from(root.querySelectorAll('button'));
        const moreBtn = buttons.find(b => {
            const aria = (b.getAttribute('aria-label') || '').toLowerCase();
            const txt = (b.innerText || '').trim().toLowerCase();
            const hasOverflowIcon = !!b.querySelector('svg[data-test-icon*=""overflow""], use[href*=""overflow""]');
            return aria.includes('more actions') || aria.includes('daha fazla') || aria.includes('diğer') ||
                   txt === 'more' || txt === 'daha fazla' || txt === '…' || txt === '...' || hasOverflowIcon;
        });
        if (!moreBtn) return 'not_found';
        moreBtn.click();
        return 'clicked';
    })();";

    private const string ClickRemoveConnectionJs = @"(() => {
        const candidates = Array.from(document.querySelectorAll(
            '.artdeco-dropdown__content [role=""button""], .artdeco-dropdown__content button, .artdeco-dropdown__content li, [role=""menu""] [role=""menuitem""], main [role=""button""], main button, div[role=""button""]'
        ));
        const removeEl = candidates.find(el => {
            const aria = (el.getAttribute('aria-label') || '').toLowerCase();
            const txt = (el.innerText || '').trim().toLowerCase();
            return aria.includes('remove connection') || aria.includes('bağlantıyı kaldır') ||
                   txt.includes('remove connection') || txt.includes('bağlantıyı kaldır') || txt.includes('bağlantıyı sil');
        });
        if (!removeEl) return 'not_found';
        const clickable = removeEl.closest('[role=""button""], button, [role=""menuitem""]') || removeEl;
        clickable.click();
        return 'clicked';
    })();";

    private const string ConfirmRemoveModalJs = @"(() => {
        const modal = document.querySelector('.artdeco-modal, [role=""dialog""]');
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
    })();";
    public MainWindow()
    {
        InitializeComponent();
        InitStaticFilters();
        ApplyLocalization();

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (_showingInvitationsTab) ApplyInvitationsFilter();
            else _ = ApplyFiltersAndStatsAsync();
        };

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private void InitStaticFilters()
    {
        int prevStatus = Math.Max(0, CmbStatus.SelectedIndex);
        CmbStatus.ItemsSource = new[]
        {
            Loc.S("Tümü", "All"),
            Loc.S("İşaretsiz", "Unmarked"),
            Loc.S("Kalsın", "Keep"),
            Loc.S("İncele", "Review"),
            Loc.S("Silinecek", "To Remove")
        };
        CmbStatus.SelectedIndex = Math.Min(prevStatus, 4);

        int prevInteraction = Math.Max(0, CmbInteraction.SelectedIndex);
        CmbInteraction.ItemsSource = new[]
        {
            Loc.S("Tümü", "All"),
            Loc.S("Etkileşim Var (Mesaj/Onay)", "Has Interaction (Msg/End.)"),
            Loc.S("Mesajlaşılanlar", "Messaged"),
            Loc.S("Onaylaşılanlar", "Endorsed"),
            Loc.S("Sıfır Etkileşim (Tanımadıklarım)", "Zero Interaction (Unknowns)"),
            Loc.S("Beni Ekleyenler", "Incoming Invites"),
            Loc.S("Benim Eklediklerim", "Sent by Me")
        };
        CmbInteraction.SelectedIndex = Math.Min(prevInteraction, 6);
    }

    private void ApplyLocalization()
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;

        Title = Loc.S("LinkedIn Bağlantı Yöneticisi", "LinkedIn Connection Manager");
        TxtAppTitle.Text = Title;
        BtnToggleLang.Content = Loc.IsEn ? "TR" : "EN";

        MenuFile.Header = Loc.S("Dosya", "File");
        MenuImportCsv.Header = Loc.S("CSV İçe Aktar...", "Import CSV...");
        MenuImportInvitations.Header = Loc.S("Davetiyeleri İçe Aktar (ZIP / CSV)...", "Import Invitations (ZIP / CSV)...");
        MenuExportCsv.Header = Loc.S("CSV Dışa Aktar...", "Export CSV...");
        MenuBackupDb.Header = Loc.S("DB Yedekle...", "Backup DB...");
        MenuExit.Header = Loc.S("Çıkış", "Exit");
        MenuHelp.Header = Loc.S("Yardım", "Help");
        MenuAbout.Header = Loc.S("Hakkında", "About");

        BtnImportCsv.Content = Loc.S("CSV İçe Aktar", "Import CSV");
        BtnLazyLoadPhotos.Content = _lazyScanCts != null
            ? Loc.S("Taramayı Durdur", "Stop Scan")
            : Loc.S("Fotoları Yükle", "Load Photos");
        BtnLazyLoadPhotos.ToolTip = Loc.S("Ekranda görünen kişilerin fotoğraflarını lazy loading ile yükler", "Lazily loads photos of visible connections");
        BtnRegionSearch.Content = Loc.S("Bölge Ara (1.)", "Region Search");
        BtnRegionSearch.ToolTip = Loc.S("LinkedIn 1. derece + Konum aramasını sağ panelde açar", "Opens LinkedIn 1st-degree + Location search in the right panel");
        BtnRemoveQueue.Content = _removeQueueCts != null
            ? Loc.S("Kuyruğu Durdur", "Stop Queue")
            : Loc.S("Kuyruğu Kaldır", "Run Queue");
        BtnRemoveQueue.ToolTip = Loc.S("'Silinecek' işaretli kişileri güvenli hızda kaldırır", "Removes connections marked 'To Remove' at a safe pace");
        BtnExportCsv.Content = Loc.S("CSV Dışa Aktar", "Export CSV");
        BtnExportCsv.ToolTip = Loc.S("Silinecekler kuyruğunu veya tüm bağlantıları CSV olarak dışa aktarır", "Exports remove queue or full connections backup to CSV");
        BtnBackupDb.Content = Loc.S("DB Yedekle", "Backup DB");
        BtnBackupDb.ToolTip = Loc.S("SQLite veritabanının güvenli yedeğini oluşturur", "Creates a safe online backup of the SQLite database");

        LblStatActive.Text = Loc.S("Aktif Bağlantı", "Active Connections");
        LblStatRemoved.Text = Loc.S("Kaldırılanlar", "Removed");
        LblStatKeep.Text = Loc.S("Kalsın", "Keep");
        LblStatReview.Text = Loc.S("İncele", "Review");
        LblStatRemove.Text = Loc.S("Silinecek", "To Remove");
        LblStatFiltered.Text = Loc.S("Görünen", "Visible");

        CardActive.ToolTip = Loc.S("Aktif bağlantıları göster", "Show active connections");
        CardRemoved.ToolTip = Loc.S("Kaldırılan kişileri göster", "Show removed connections");
        CardKeep.ToolTip = Loc.S("'Kalsın' işaretlileri filtrele", "Filter 'Keep' connections");
        CardReview.ToolTip = Loc.S("'İncele' işaretlileri filtrele", "Filter 'Review' connections");
        CardRemove.ToolTip = Loc.S("'Silinecek' işaretlileri filtrele", "Filter 'To Remove' connections");

        LblFilterHeader.Text = Loc.S("Filtreleme ve Gruplama", "Filter & Group");
        LblSearch.Text = Loc.S("Arama (Ad, Unvan, Konum, Grup, Not)", "Search (Name, Headline, Location, Group, Note)");
        LblYear.Text = Loc.S("Bağlantı Yılı", "Connected Year");
        LblStatus.Text = Loc.S("Durum", "Status");
        LblGroupFilter.Text = Loc.S("Grup", "Group");
        LblLocation.Text = Loc.S("Konum", "Location");
        LblInteraction.Text = Loc.S("Etkileşim / Tanıdıklık", "Interaction / Familiarity");
        ChkAutoPreview.Content = Loc.S("Tıklayınca sağda profili aç", "Open profile on click");
        ChkAutoDetectRemoved.Content = Loc.S("Bağlantı kesilmişse otomatik gizle", "Auto-hide if disconnected");
        BtnResetFilters.Content = Loc.S("Filtreleri Temizle", "Reset Filters");

        LblAutoSettings.Text = Loc.S("Otomasyon Ayarları", "Automation Settings");
        LblQueueLimit.Text = Loc.S("Kuyruk Limiti", "Queue Limit");
        LblDelayRange.Text = Loc.S("Bekleme (Min/Max sn)", "Delay (Min/Max s)");
        LblPhotoLimit.Text = Loc.S("Foto Tarama Limiti", "Photo Scan Limit");
        LblShortcutsHeader.Text = Loc.S("Kısayollar & Bilgi", "Shortcuts & Info");
        TxtShortcutsInfo.Text = Loc.S(
            "• K: Kalsın, I: İncele, S/Del: Silinecek, Esc: Temizle\n• Ctrl+F: Arama, Ctrl+Z: Son işlemi geri al\n• Tüm veriler connections.db içinde anlık saklanır.\n• Aktif fotoğraflar %TEMP%\\linkedin_photo_cache içinde tutulur; kaldırılan veya kalıcı silinen kişilerin fotoğrafları otomatik silinir.",
            "• K: Keep, I: Review, S/Del: To Remove, Esc: Clear\n• Ctrl+F: Search, Ctrl+Z: Undo last action\n• All changes are saved instantly to connections.db.\n• Active photos are cached in %TEMP%\\linkedin_photo_cache; photos of removed or deleted people are deleted automatically.");

        BtnDeletePermanent.Content = Loc.S("DB'den Tamamen Sil", "Delete Permanently");
        BtnDeletePermanent.ToolTip = Loc.S("Seçili kişileri SQLite veritabanından kalıcı olarak siler", "Permanently deletes selected rows from SQLite");
        LblSelected.Text = Loc.S("Seçilen:", "Selected:");
        BtnMarkKeep.Content = Loc.S("Kalsın", "Keep");
        BtnMarkKeep.ToolTip = Loc.S("Kısayol: K", "Shortcut: K");
        BtnMarkReview.Content = Loc.S("İncele", "Review");
        BtnMarkReview.ToolTip = Loc.S("Kısayol: I", "Shortcut: I");
        BtnMarkRemove.Content = Loc.S("Silinecek", "To Remove");
        BtnMarkRemove.ToolTip = Loc.S("Kısayol: S veya Delete", "Shortcut: S or Delete");
        BtnMarkClear.Content = Loc.S("İşareti Kaldır", "Clear Mark");
        BtnMarkClear.ToolTip = Loc.S("Kısayol: Esc", "Shortcut: Esc");
        BtnRestoreActive.Content = Loc.S("Aktife Geri Al", "Restore to Active");
        BtnOpenProfiles.Content = Loc.S("Dış Tarayıcıda Aç", "Open in Browser");
        LblAssignGroup.Text = Loc.S("Grup:", "Group:");
        BtnAssignGroup.Content = Loc.S("Gruba Ata", "Assign Group");
        LblAssignNote.Text = Loc.S("Not:", "Note:");
        BtnAssignNote.Content = Loc.S("Not Ekle", "Add Note");

        ChkSelectAll.ToolTip = Loc.S("Görünenlerin tümünü seç / temizle", "Select / deselect all visible rows");
        ColPhoto.Header = Loc.S("Foto", "Photo");
        ColFullName.Header = Loc.S("Ad Soyad", "Full Name");
        ColHeadline.Header = Loc.S("Unvan", "Headline");
        ColLocation.Header = Loc.S("Konum", "Location");
        ColInteraction.Header = Loc.S("Etkileşim", "Interaction");
        ColDate.Header = Loc.S("Tarih", "Date");
        ColStatus.Header = Loc.S("Durum", "Status");
        ColRemovedAt.Header = Loc.S("Kaldırılma", "Removed At");
        ColGroup.Header = Loc.S("Grup", "Group");
        ColNote.Header = Loc.S("Not", "Note");

        LblPreviewHeader.Text = Loc.S("LinkedIn Canlı Önizleme", "LinkedIn Live Preview");
        BtnWebHome.Content = Loc.S("Ana Sayfa", "Home");
        BtnExtractNow.Content = Loc.S("Fotoyu Çek", "Fetch Photo");
        BtnRemoveSingle.Content = _showingInvitationsTab
            ? Loc.S("Davetiyeyi Geri Al", "Withdraw Invite")
            : Loc.S("Bu Kişiyi Kaldır", "Remove Connection");

        BtnImportInvitations.Content = Loc.S("ZIP / CSV İçe Aktar", "Import ZIP / CSV");
        BtnSyncInvitations.Content = _invSyncCts != null
            ? Loc.S("Taramayı Durdur", "Stop Sync")
            : Loc.S("LinkedIn'den Senkronize Et", "Sync from LinkedIn");
        BtnOpenSentPage.Content = Loc.S("Gönderilenler Sayfası", "Sent Invitations Page");
        BtnWithdrawQueue.Content = _withdrawQueueCts != null
            ? Loc.S("İptali Durdur", "Stop Withdraw")
            : Loc.S("Seçilenleri İptal Et", "Withdraw Selected");
        ColInvPhoto.Header = Loc.S("Foto", "Photo");
        ColInvName.Header = Loc.S("Ad Soyad", "Full Name");
        ColInvDirection.Header = Loc.S("Yön", "Direction");
        ColInvDate.Header = Loc.S("Gönderim Tarihi", "Sent At");
        ColInvStatus.Header = Loc.S("Durum", "Status");
        ColInvMessage.Header = Loc.S("Mesaj", "Message");

        int prevInvFilter = Math.Max(0, CmbInvFilter.SelectedIndex);
        CmbInvFilter.ItemsSource = new[]
        {
            Loc.S("Bekleyen Gönderilenler", "Pending Sent"),
            Loc.S("Tüm Gönderilenler", "All Sent"),
            Loc.S("Alınan Davetiyeler", "Received"),
            Loc.S("İptal Edilenler", "Withdrawn"),
            Loc.S("Tümü", "All")
        };
        CmbInvFilter.SelectedIndex = Math.Min(prevInvFilter, 4);

        InitStaticFilters();
        RelabelDynamicCombo(CmbYear, Loc.S("Tüm Yıllar", "All Years"), null);
        RelabelDynamicCombo(CmbGroup, Loc.S("Tüm Gruplar", "All Groups"), Loc.S("(Grupsuz)", "(No Group)"));
        RelabelDynamicCombo(CmbLocation, Loc.S("Tüm Konumlar", "All Locations"), Loc.S("(Konumsuz)", "(No Location)"));

        BtnTabActive.Content = Loc.F("Aktif Bağlantılar ({0})", "Active Connections ({0})", StatActive.Text);
        BtnTabRemoved.Content = Loc.F("Kaldırılanlar ({0})", "Removed ({0})", StatRemoved.Text);
        UpdateInvitationsTabLabel();
        UpdateSelectionCount();

        foreach (var item in _allItems)
            item.RefreshLocalizedLabels();
        foreach (var inv in _allInvitations)
            inv.RefreshLocalizedLabels();

        _isInitializing = prevInit;
    }

    private static void RelabelDynamicCombo(ComboBox combo, string allLabel, string? emptyLabel)
    {
        if (combo.ItemsSource is not IEnumerable<string> existing) return;
        int idx = Math.Max(0, combo.SelectedIndex);
        var list = existing.ToList();
        if (list.Count > 0) list[0] = allLabel;
        if (emptyLabel != null && list.Count > 1) list[1] = emptyLabel;
        combo.ItemsSource = list;
        combo.SelectedIndex = Math.Min(idx, Math.Max(0, list.Count - 1));
    }

    private void BtnToggleLang_Click(object sender, RoutedEventArgs e)
    {
        Loc.Toggle();
        ApplyLocalization();
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var ct = _closingCts.Token;

        try
        {
            var cacheWarmupTask = AvatarCacheService.WarmupIndexAsync(_cacheDir, ct);

            (_dataDir, _webProfileDir) = await Task.Run(() =>
            {
                string dataDir = ResolveDataDir();
                string webDir = Path.Combine(dataDir, "webview_profile");
                Directory.CreateDirectory(_cacheDir);
                Directory.CreateDirectory(webDir);
                return (dataDir, webDir);
            }, ct);

            string dbPath = Path.Combine(_dataDir, "connections.db");
            _db = await Task.Run(() => new DatabaseService(dbPath), ct);

            int cleaned = await _db.CleanupClosedAccountsAsync(ct);
            string? startupMsg = cleaned > 0
                ? $"{cleaned:N0} kapatılmış/boş kayıt veritabanından temizlendi."
                : null;

            if (await _db.GetCountAsync(ct) == 0)
            {
                string defaultCsv = Path.Combine(_dataDir, "Connections.csv");
                if (File.Exists(defaultCsv))
                {
                    var (added, _) = await _db.ImportFromCsvAsync(defaultCsv, ct);
                    startupMsg = $"Connections.csv SQLite veritabanına aktarıldı ({added:N0} kayıt).";
                }
            }

            await cacheWarmupTask;
            _avatarIndexReady = true;

            await LoadFromDatabaseAsync(ct, resetFilters: true);
            await LoadInvitationsFromDbAsync(ct);

            string? interactionFolder = await Task.Run(() => FindInteractionCsvFolder(_dataDir), ct);
            if (interactionFolder != null)
            {
                var (matched, msgs, endorsements, invites) = await _db.ImportInteractionsFromFolderAsync(interactionFolder, ct);
                await LoadFromDatabaseAsync(ct, resetFilters: true);
            await LoadInvitationsFromDbAsync(ct);
                startupMsg = $"Etkileşim verileri aktarıldı: {matched:N0} kişi eşleşti ({msgs:N0} mesaj, {endorsements:N0} onay, {invites:N0} davet).";
            }


            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_closingCts.IsCancellationRequested)
                    _ = InitWebViewAsync();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Başlatma hatası", ex);
        }
    }

    private static string? FindInteractionCsvFolder(string dataDir)
    {
        string[] interactionFiles =
        [
            "messages.csv",
            "Endorsement_Given_Info.csv",
            "Endorsement_Received_Info.csv",
            "Invitations.csv"
        ];

        string[] candidates =
        [
            Path.Combine(dataDir, "desktop-csharp", "Assets", "csv"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Assets", "csv")),
            Path.Combine(dataDir, "Assets", "csv"),
            Path.Combine(AppContext.BaseDirectory, "Assets", "csv")
        ];

        foreach (string dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            if (interactionFiles.Any(f => File.Exists(Path.Combine(dir, f))))
                return dir;
        }
        return null;
    }

    private static string ResolveDataDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "connections.db")) ||
                File.Exists(Path.Combine(dir.FullName, "Connections.csv")))
            {
                return dir.FullName;
            }
        }

        string appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LinkedInManager");
        Directory.CreateDirectory(appData);
        return appData;
    }

    private void LogError(string context, Exception ex, bool updateStatus = true)
    {
        try
        {
            string logDir = string.IsNullOrWhiteSpace(_dataDir) ? Path.GetTempPath() : _dataDir;
            string logPath = Path.Combine(logDir, "error.log");
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex.GetType().Name} - {ex.Message}{Environment.NewLine}";
            _ = Task.Run(() =>
            {
                try
                {
                    lock (LogLock)
                        File.AppendAllText(logPath, line);
                }
                catch { }
            });
        }
        catch { }

    }

    private async Task LoadFromDatabaseAsync(CancellationToken ct, bool resetFilters = false)
    {
        if (_db == null) return;

        var prevFilter = resetFilters
            ? new FilterSnapshot(false, 0, 0, "", 0, "", 0, "", 0, "")
            : CaptureFilterSnapshot();

        var items = await _db.LoadAllAsync(ct);
        string cacheDir = _cacheDir;
        string allYearsLabel = Loc.S("Tüm Yıllar", "All Years");
        string allGroupsLabel = Loc.S("Tüm Gruplar", "All Groups");
        string noGroupLabel = Loc.S("(Grupsuz)", "(No Group)");
        string allLocationsLabel = Loc.S("Tüm Konumlar", "All Locations");
        string noLocationLabel = Loc.S("(Konumsuz)", "(No Location)");

        var (years, filterGroups, assignGroups, locations, removedKeys, initialResult) = await Task.Run(() =>
        {
            var yearSet = new HashSet<string>();
            var groupSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var locationSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var removed = new List<string>();

            foreach (var item in items)
            {
                if (!string.IsNullOrEmpty(item.ConnectedYear)) yearSet.Add(item.ConnectedYear);
                if (!string.IsNullOrWhiteSpace(item.Group)) groupSet.Add(item.Group);
                if (!string.IsNullOrWhiteSpace(item.Location)) locationSet.Add(item.Location);
                if (item.Status == ConnectionStatus.Removed) removed.Add(item.Key);
            }

            var yearList = new List<string>(yearSet.Count + 1) { allYearsLabel };
            yearList.AddRange(yearSet.OrderByDescending(y => y));

            var sortedGroups = groupSet.OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList();
            var filterGroupList = new List<string>(sortedGroups.Count + 2) { allGroupsLabel, noGroupLabel };
            filterGroupList.AddRange(sortedGroups);

            var locationList = new List<string>(locationSet.Count + 2) { allLocationsLabel, noLocationLabel };
            locationList.AddRange(locationSet.OrderBy(l => l, StringComparer.OrdinalIgnoreCase));

            var effectiveFilter = prevFilter with
            {
                YearIndex = prevFilter.YearIndex > 0 && yearSet.Contains(prevFilter.Year) ? prevFilter.YearIndex : 0,
                GroupIndex = prevFilter.GroupIndex == 1 || (prevFilter.GroupIndex > 1 && groupSet.Contains(prevFilter.Group)) ? prevFilter.GroupIndex : 0,
                LocationIndex = prevFilter.LocationIndex == 1 || (prevFilter.LocationIndex > 1 && locationSet.Contains(prevFilter.Location)) ? prevFilter.LocationIndex : 0
            };
            var result = ComputeFilterAndStats(items, effectiveFilter, ct);

            return (yearList, filterGroupList, sortedGroups, locationList, removed, result);
        }, ct);

        if (ct.IsCancellationRequested) return;

        if (removedKeys.Count > 0)
            _ = Task.Run(() => AvatarCacheService.DeleteCachedPhotos(cacheDir, removedKeys));

        CancelPendingFilter();
        _searchDebounceTimer.Stop();

        _isInitializing = true;
        _allItems = items;
        _undoStack.Clear();
        _avatarLoadingKeys.Clear();

        if (resetFilters)
        {
            _showingRemovedTab = false;
            TxtSearch.Text = "";
            CmbStatus.SelectedIndex = 0;
            CmbInteraction.SelectedIndex = 0;
        }

        string? prevYear = resetFilters ? null : CmbYear.SelectedItem as string;
        CmbYear.ItemsSource = years;
        CmbYear.SelectedItem = prevYear != null && years.Contains(prevYear) ? prevYear : allYearsLabel;

        string? prevGroup = resetFilters ? null : CmbGroup.SelectedItem as string;
        CmbGroup.ItemsSource = filterGroups;
        CmbGroup.SelectedItem = prevGroup != null && filterGroups.Contains(prevGroup) ? prevGroup : allGroupsLabel;

        string prevAssignGroup = CmbAssignGroup.Text;
        CmbAssignGroup.ItemsSource = assignGroups;
        CmbAssignGroup.Text = prevAssignGroup;

        string? prevLocation = resetFilters ? null : CmbLocation.SelectedItem as string;
        CmbLocation.ItemsSource = locations;
        CmbLocation.SelectedItem = prevLocation != null && locations.Contains(prevLocation) ? prevLocation : allLocationsLabel;

        ApplyFilterResultToUi(initialResult);
        _isInitializing = false;
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _webProfileDir);
            if (_closingCts.IsCancellationRequested) return;

            await LinkedInWebView.EnsureCoreWebView2Async(env);
            if (_closingCts.IsCancellationRequested) return;

            LinkedInWebView.NavigationCompleted += LinkedInWebView_NavigationCompleted;
            _webReady = true;
            LinkedInWebView.CoreWebView2.Navigate("https://www.linkedin.com/feed/");
        }
        catch (Exception ex)
        {
            LogError("WebView2 başlatılamadı", ex);
        }
    }

    private async void LinkedInWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _navTcs?.TrySetResult(e.IsSuccess);
        if (!e.IsSuccess || _closingCts.IsCancellationRequested) return;
        if (_lazyScanCts != null || _removeQueueCts != null || _invSyncCts != null || _withdrawQueueCts != null) return;

        string currentUrl = LinkedInWebView.Source?.ToString() ?? "";
        if (!currentUrl.Contains("linkedin.com/in/", StringComparison.OrdinalIgnoreCase)) return;

        if (_activePreviewItem != null)
        {
            var target = _activePreviewItem;
            try
            {
                await Task.Delay(1200, _closingCts.Token);
                if (_closingCts.IsCancellationRequested || !ReferenceEquals(target, _activePreviewItem)) return;
                await ExtractMetadataForItemAsync(target);
            }
            catch (OperationCanceledException) { }
        }
        else if (_activeInvitation != null)
        {
            var targetInv = _activeInvitation;
            try
            {
                await Task.Delay(1200, _closingCts.Token);
                if (_closingCts.IsCancellationRequested || !ReferenceEquals(targetInv, _activeInvitation)) return;
                await ExtractPhotoForInvitationAsync(targetInv);
            }
            catch (OperationCanceledException) { }
        }
    }

    private async Task ExtractPhotoForInvitationAsync(InvitationItem inv)
    {
        if (!_webReady || LinkedInWebView.CoreWebView2 == null || _closingCts.IsCancellationRequested) return;
        string expectedSlug = CsvService.NormalizeProfileSlug(inv.ProfileUrl);
        string currentSlug = CsvService.NormalizeProfileSlug(LinkedInWebView.Source?.ToString());
        if (expectedSlug.Length > 0 && currentSlug.Length > 0 && !expectedSlug.Equals(currentSlug, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            string raw = await LinkedInWebView.CoreWebView2.ExecuteScriptAsync(ExtractProfileJs);
            string? unescaped = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(unescaped)) return;
            using var doc = JsonDocument.Parse(unescaped);
            string photoUrl = doc.RootElement.TryGetProperty("photo", out var p) ? p.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(photoUrl)) return;
            var img = await AvatarCacheService.DownloadAndCacheAsync(_cacheDir, inv.Key, photoUrl, _closingCts.Token);
            if (img != null && !_closingCts.IsCancellationRequested) inv.AvatarImage = img;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LogError("Davetiye fotosu okunamadı", ex, updateStatus: false); }
    }

    private async Task ExtractMetadataForItemAsync(ConnectionItem item)
    {
        if (!_webReady || LinkedInWebView.CoreWebView2 == null || _closingCts.IsCancellationRequested) return;
        string expectedSlug = CsvService.NormalizeProfileSlug(item.Url);
        string currentSlug = CsvService.NormalizeProfileSlug(LinkedInWebView.Source?.ToString());
        if (expectedSlug.Length > 0 && currentSlug.Length > 0 && !expectedSlug.Equals(currentSlug, StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            string raw = await LinkedInWebView.CoreWebView2.ExecuteScriptAsync(ExtractProfileJs);
            string? unescaped = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(unescaped)) return;

            using var doc = JsonDocument.Parse(unescaped);
            var root = doc.RootElement;
            string photoUrl = root.TryGetProperty("photo", out var p) ? p.GetString() ?? "" : "";
            string location = root.TryGetProperty("location", out var l) ? l.GetString() ?? "" : "";
            string headline = root.TryGetProperty("headline", out var h) ? h.GetString() ?? "" : "";
            bool notConnected = root.TryGetProperty("notConnected", out var nc) && nc.GetBoolean();

            bool locationChanged = !string.IsNullOrWhiteSpace(location) && item.Location != location;
            bool changed = false;
            if (locationChanged) { item.Location = location; changed = true; }
            if (!string.IsNullOrWhiteSpace(headline) && item.Headline != headline) { item.Headline = headline; changed = true; }

            if (notConnected && ChkAutoDetectRemoved.IsChecked == true && item.Status != ConnectionStatus.Removed)
            {
                item.Status = ConnectionStatus.Removed;
                item.RemovedAt = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
                item.AvatarImage = null;
                string cacheDir = _cacheDir;
                string key = item.Key;
                await Task.Run(() => AvatarCacheService.DeleteCachedPhoto(cacheDir, key));
                if (_db != null) await _db.UpdateItemsAsync(new[] { item }, _closingCts.Token);
                if (locationChanged) await RefreshLocationComboAsync(_closingCts.Token);
                await ApplyFiltersAndStatsAsync();
            }
            else if (changed && _db != null)
            {
                await _db.UpdateItemsAsync(new[] { item }, _closingCts.Token);
                if (locationChanged) await RefreshLocationComboAsync(_closingCts.Token);
            }

            if (item.Status != ConnectionStatus.Removed && !string.IsNullOrWhiteSpace(photoUrl) && !_closingCts.IsCancellationRequested)
            {
                var img = await AvatarCacheService.DownloadAndCacheAsync(_cacheDir, item.Key, photoUrl, _closingCts.Token);
                if (img != null && !_closingCts.IsCancellationRequested)
                {
                    item.AvatarImage = img;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Profil verisi okunamadı", ex);
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _closingCts.Cancel();
        _lazyScanCts?.Cancel();
        _removeQueueCts?.Cancel();
        CancelPendingFilter();

        var removedKeys = new List<string>();
        foreach (var item in _allItems)
        {
            if (item.Status == ConnectionStatus.Removed)
                removedKeys.Add(item.Key);
            if (item.AvatarImage != null)
                item.AvatarImage = null;
        }

        if (removedKeys.Count > 0)
            AvatarCacheService.DeleteCachedPhotos(_cacheDir, removedKeys);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (LinkedInWebView.IsKeyboardFocusWithin) return;

        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && e.Key == Key.F)
        {
            TxtSearch.Focus();
            TxtSearch.SelectAll();
            e.Handled = true;
            return;
        }

        if (IsEditingTextControl(e.OriginalSource as DependencyObject) ||
            IsEditingTextControl(Keyboard.FocusedElement as DependencyObject))
        {
            return;
        }

        if (mods == ModifierKeys.Control && e.Key == Key.Z)
        {
            e.Handled = true;
            _ = UndoLastChangeAsync();
            return;
        }

        if (mods != ModifierKeys.None) return;

        switch (e.Key)
        {
            case Key.K:
                e.Handled = true;
                _ = SetSelectedStatusAsync(ConnectionStatus.Keep, "Kalsın");
                break;
            case Key.I:
                e.Handled = true;
                _ = SetSelectedStatusAsync(ConnectionStatus.Review, "İncele");
                break;
            case Key.S:
            case Key.Delete:
                e.Handled = true;
                _ = SetSelectedStatusAsync(ConnectionStatus.Remove, "Silinecek");
                break;
            case Key.Escape:
                e.Handled = true;
                _ = SetSelectedStatusAsync(ConnectionStatus.Unmarked, "İşaretsiz");
                break;
        }
    }

    private static bool IsEditingTextControl(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is TextBoxBase) return true;
            if (dep is ComboBox cb && cb.IsEditable) return true;
            dep = dep is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void PushUndo(string description, IReadOnlyList<ConnectionItem> items, bool affectsGroups = false)
    {
        if (items.Count == 0) return;

        var snapshots = new List<ItemSnapshot>(items.Count);
        foreach (var item in items)
            snapshots.Add(new ItemSnapshot(item, item.Status, item.Group, item.Note, item.RemovedAt));

        while (_undoStack.Count >= MaxUndoEntries)
            _undoStack.RemoveFirst();

        _undoStack.AddLast(new UndoEntry(description, snapshots, affectsGroups));
    }

    private void PruneDeletedFromUndo(HashSet<ConnectionItem> deletedSet)
    {
        var node = _undoStack.First;
        while (node != null)
        {
            var next = node.Next;
            var remaining = node.Value.Snapshots.Where(s => !deletedSet.Contains(s.Item)).ToList();
            if (remaining.Count == 0)
                _undoStack.Remove(node);
            else if (remaining.Count != node.Value.Snapshots.Count)
                node.Value = node.Value with { Snapshots = remaining };
            node = next;
        }
    }

    private async Task UndoLastChangeAsync()
    {
        if (_isUndoing) return;
        if (_undoStack.Count == 0)
        {
            return;
        }

        _isUndoing = true;
        var entry = _undoStack.Last!.Value;
        _undoStack.RemoveLast();

        try
        {
            var affected = new List<ConnectionItem>(entry.Snapshots.Count);
            foreach (var snap in entry.Snapshots)
            {
                snap.Item.Status = snap.Status;
                snap.Item.Group = snap.Group;
                snap.Item.Note = snap.Note;
                snap.Item.RemovedAt = snap.RemovedAt;
                affected.Add(snap.Item);
            }

            if (_db != null) await _db.UpdateItemsAsync(affected, _closingCts.Token);
            if (entry.AffectsGroups) await RefreshGroupComboAsync(_closingCts.Token);
            await ApplyFiltersAndStatsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Geri alma hatası", ex);
        }
        finally
        {
            _isUndoing = false;
        }
    }

    private void GridConnections_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (_closingCts.IsCancellationRequested || !_avatarIndexReady) return;
        if (e.Row.Item is not ConnectionItem item || item.AvatarImage != null || item.Status == ConnectionStatus.Removed) return;

        string key = item.Key;
        if (!AvatarCacheService.HasCachedPhoto(_cacheDir, key)) return;
        if (!_avatarLoadingKeys.Add(key)) return;

        _ = LoadRowAvatarAsync(item, key, _closingCts.Token);
    }

    private async Task LoadRowAvatarAsync(ConnectionItem item, string key, CancellationToken ct)
    {
        try
        {
            var img = await AvatarCacheService.LoadFromDiskAsync(_cacheDir, key, ct);
            if (ct.IsCancellationRequested || img == null) return;
            item.AvatarImage = img;
        }
        catch (OperationCanceledException) { }
        finally
        {
            _avatarLoadingKeys.Remove(key);
        }
    }

    private async Task RefreshGroupComboAsync(CancellationToken ct)
    {
        var source = _allItems;
        var (filterGroups, assignGroups) = await Task.Run(() =>
        {
            var groupSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in source)
            {
                if (!string.IsNullOrWhiteSpace(item.Group))
                    groupSet.Add(item.Group);
            }

            var sorted = groupSet.OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList();
            var filterList = new List<string>(sorted.Count + 2) { Loc.S("Tüm Gruplar", "All Groups"), Loc.S("(Grupsuz)", "(No Group)") };
            filterList.AddRange(sorted);
            return (filterList, sorted);
        }, ct);

        if (ct.IsCancellationRequested) return;

        _isInitializing = true;
        string? prev = CmbGroup.SelectedItem as string;
        CmbGroup.ItemsSource = filterGroups;
        CmbGroup.SelectedItem = prev != null && filterGroups.Contains(prev) ? prev : filterGroups[0];

        string prevAssign = CmbAssignGroup.Text;
        CmbAssignGroup.ItemsSource = assignGroups;
        CmbAssignGroup.Text = prevAssign;
        _isInitializing = false;
    }

    private async Task RefreshLocationComboAsync(CancellationToken ct)
    {
        var source = _allItems;
        var locations = await Task.Run(() =>
        {
            var locationSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in source)
            {
                if (!string.IsNullOrWhiteSpace(item.Location))
                    locationSet.Add(item.Location);
            }

            var list = new List<string>(locationSet.Count + 2) { Loc.S("Tüm Konumlar", "All Locations"), Loc.S("(Konumsuz)", "(No Location)") };
            list.AddRange(locationSet.OrderBy(l => l, StringComparer.OrdinalIgnoreCase));
            return list;
        }, ct);

        if (ct.IsCancellationRequested) return;

        _isInitializing = true;
        string? prev = CmbLocation.SelectedItem as string;
        CmbLocation.ItemsSource = locations;
        CmbLocation.SelectedItem = prev != null && locations.Contains(prev) ? prev : locations[0];
        _isInitializing = false;
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void Filter_Changed(object sender, EventArgs e)
    {
        if (_isInitializing) return;
        _searchDebounceTimer.Stop();
        _ = ApplyFiltersAndStatsAsync();
    }

    private FilterSnapshot CaptureFilterSnapshot() => new(
        _showingRemovedTab,
        Math.Max(0, CmbStatus.SelectedIndex),
        Math.Max(0, CmbYear.SelectedIndex),
        CmbYear.SelectedItem as string ?? "",
        Math.Max(0, CmbGroup.SelectedIndex),
        CmbGroup.SelectedItem as string ?? "",
        Math.Max(0, CmbLocation.SelectedIndex),
        CmbLocation.SelectedItem as string ?? "",
        Math.Max(0, CmbInteraction.SelectedIndex),
        TxtSearch.Text.Trim());

    private void CancelPendingFilter()
    {
        var prev = _filterCts;
        _filterCts = null;
        if (prev != null)
        {
            prev.Cancel();
            prev.Dispose();
        }
    }

    private static void SetItemsSourcePreservingSort(DataGrid grid, System.Collections.IEnumerable source)
    {
        var sortDescs = grid.Items.SortDescriptions.ToList();
        var colDirs = grid.Columns.Where(c => c.SortDirection != null).Select(c => (c, c.SortDirection)).ToList();
        var sv = FindVisualChild<ScrollViewer>(grid);
        double vOffset = sv?.VerticalOffset ?? 0;

        grid.ItemsSource = source;

        if (sortDescs.Count > 0)
        {
            using (grid.Items.DeferRefresh())
            {
                grid.Items.SortDescriptions.Clear();
                foreach (var sd in sortDescs) grid.Items.SortDescriptions.Add(sd);
            }
            foreach (var (col, dir) in colDirs) col.SortDirection = dir;
        }

        if (sv != null && vOffset > 0)
            sv.ScrollToVerticalOffset(vOffset);
    }

    private void ApplyFilterResultToUi(FilterResult result)
    {
        _filteredItems = result.Filtered;
        SetItemsSourcePreservingSort(GridConnections, _filteredItems);

        StatActive.Text = result.Active.ToString("N0");
        StatRemoved.Text = result.Removed.ToString("N0");
        StatKeep.Text = result.Keep.ToString("N0");
        StatReview.Text = result.Review.ToString("N0");
        StatRemove.Text = result.Remove.ToString("N0");
        StatFiltered.Text = result.Filtered.Count.ToString("N0");

        BtnTabActive.Content = Loc.F("Aktif Bağlantılar ({0:N0})", "Active Connections ({0:N0})", result.Active);
        BtnTabRemoved.Content = Loc.F("Kaldırılanlar ({0:N0})", "Removed ({0:N0})", result.Removed);
        UpdateTabStyles();
        UpdateSelectionCount();
    }

    private async Task ApplyFiltersAndStatsAsync()
    {
        if (_closingCts.IsCancellationRequested) return;

        CancelPendingFilter();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
        _filterCts = cts;

        var ct = cts.Token;
        var snapshot = CaptureFilterSnapshot();
        var source = _allItems;

        try
        {
            var result = await Task.Run(() => ComputeFilterAndStats(source, snapshot, ct), ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(_filterCts, cts)) return;

            ApplyFilterResultToUi(result);
        }
        catch (OperationCanceledException) { }
    }

    private static FilterResult ComputeFilterAndStats(List<ConnectionItem> items, FilterSnapshot f, CancellationToken ct)
    {
        int active = 0, removed = 0, keep = 0, review = 0, remove = 0;

        bool filterStatus = !f.ShowingRemovedTab && f.StatusIndex > 0;
        ConnectionStatus targetStatus = f.StatusIndex switch
        {
            1 => ConnectionStatus.Unmarked,
            2 => ConnectionStatus.Keep,
            3 => ConnectionStatus.Review,
            4 => ConnectionStatus.Remove,
            _ => ConnectionStatus.Unmarked
        };
        bool filterYear = f.YearIndex > 0;
        bool filterUnassignedGroup = f.GroupIndex == 1;
        bool filterNamedGroup = f.GroupIndex > 1;
        bool filterNoLocation = f.LocationIndex == 1;
        bool filterNamedLocation = f.LocationIndex > 1;
        bool filterInteraction = f.InteractionIndex > 0;
        bool hasQuery = f.Query.Length > 0;

        bool fastAllActive = !f.ShowingRemovedTab && !filterStatus && !filterYear &&
                             !filterUnassignedGroup && !filterNamedGroup &&
                             !filterNoLocation && !filterNamedLocation &&
                             !filterInteraction && !hasQuery;

        var filtered = new List<ConnectionItem>(fastAllActive ? items.Count : Math.Min(items.Count, 1024));

        for (int i = 0; i < items.Count; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();

            var item = items[i];
            var st = item.Status;

            if (st == ConnectionStatus.Removed)
            {
                removed++;
                if (fastAllActive) continue;
            }
            else
            {
                active++;
                if (st == ConnectionStatus.Keep) keep++;
                else if (st == ConnectionStatus.Review) review++;
                else if (st == ConnectionStatus.Remove) remove++;

                if (fastAllActive)
                {
                    filtered.Add(item);
                    continue;
                }
            }

            if (f.ShowingRemovedTab)
            {
                if (st != ConnectionStatus.Removed) continue;
            }
            else
            {
                if (st == ConnectionStatus.Removed) continue;
                if (filterStatus && st != targetStatus) continue;
            }

            if (filterYear && item.ConnectedYear != f.Year) continue;
            if (filterUnassignedGroup && !string.IsNullOrWhiteSpace(item.Group)) continue;
            if (filterNamedGroup && !item.Group.Equals(f.Group, StringComparison.OrdinalIgnoreCase)) continue;
            if (filterNoLocation && !string.IsNullOrWhiteSpace(item.Location)) continue;
            if (filterNamedLocation && !item.Location.Equals(f.Location, StringComparison.OrdinalIgnoreCase)) continue;
            if (filterInteraction && !MatchesInteractionFilter(item, f.InteractionIndex)) continue;
            if (hasQuery && !MatchesQuery(item, f.Query)) continue;

            filtered.Add(item);
        }

        ct.ThrowIfCancellationRequested();
        return new FilterResult(filtered, active, removed, keep, review, remove);
    }

    private static bool MatchesInteractionFilter(ConnectionItem item, int filterIndex) => filterIndex switch
    {
        1 => item.HasInteraction,
        2 => item.MessageCount > 0,
        3 => item.EndorsementCount > 0,
        4 => !item.HasInteraction,
        5 => item.InvitationDirection == "Beni Ekledi",
        6 => item.InvitationDirection == "Ben Ekledim",
        _ => true
    };

    private static bool MatchesQuery(ConnectionItem item, string query) =>
        item.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Location.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Headline.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Url.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Note.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.ConnectedOnRaw.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void UpdateTabStyles()
    {
        bool onActive = !_showingRemovedTab && !_showingInvitationsTab;
        BtnTabActive.Background = onActive ? ActiveTabBrush : IdleTabBgBrush;
        BtnTabActive.Foreground = onActive ? Brushes.White : IdleTabFgBrush;

        BtnTabRemoved.Background = _showingRemovedTab ? RemovedTabBrush : IdleTabBgBrush;
        BtnTabRemoved.Foreground = _showingRemovedTab ? Brushes.White : IdleTabFgBrush;

        BtnTabInvitations.Background = _showingInvitationsTab ? FreezeBrush("#0F766E") : IdleTabBgBrush;
        BtnTabInvitations.Foreground = _showingInvitationsTab ? Brushes.White : IdleTabFgBrush;

        PanelConnBulk1.Visibility = _showingInvitationsTab ? Visibility.Collapsed : Visibility.Visible;
        PanelConnBulk2.Visibility = _showingInvitationsTab ? Visibility.Collapsed : Visibility.Visible;
        GridConnections.Visibility = _showingInvitationsTab ? Visibility.Collapsed : Visibility.Visible;

        PanelInvToolbar.Visibility = _showingInvitationsTab ? Visibility.Visible : Visibility.Collapsed;
        GridInvitations.Visibility = _showingInvitationsTab ? Visibility.Visible : Visibility.Collapsed;

        ColRemovedAt.Visibility = _showingRemovedTab ? Visibility.Visible : Visibility.Collapsed;
        BtnRestoreActive.Visibility = _showingRemovedTab ? Visibility.Visible : Visibility.Collapsed;
        BtnRemoveSingle.Content = _showingInvitationsTab
            ? Loc.S("Davetiyeyi Geri Al", "Withdraw Invite")
            : Loc.S("Bu Kişiyi Kaldır", "Remove Connection");
    }

    private void BtnTabActive_Click(object sender, RoutedEventArgs e)
    {
        _showingRemovedTab = false;
        _showingInvitationsTab = false;
        ClearCheckedItems();
        _ = ApplyFiltersAndStatsAsync();
    }

    private void BtnTabRemoved_Click(object sender, RoutedEventArgs e)
    {
        _showingRemovedTab = true;
        _showingInvitationsTab = false;
        ClearCheckedItems();
        _ = ApplyFiltersAndStatsAsync();
    }

    private void BtnTabInvitations_Click(object sender, RoutedEventArgs e)
    {
        _showingRemovedTab = false;
        _showingInvitationsTab = true;
        UpdateTabStyles();
        ApplyInvitationsFilter();
    }

    private async Task LoadInvitationsFromDbAsync(CancellationToken ct)
    {
        if (_db == null) return;
        _allInvitations = await _db.LoadInvitationsAsync(ct);
        UpdateInvitationsTabLabel();
        if (_showingInvitationsTab) ApplyInvitationsFilter();
    }

    private void UpdateInvitationsTabLabel()
    {
        int pendingSent = _allInvitations.Count(x => x.IsOutgoing && !x.IsConnected && x.Status == InvitationStatus.Pending);
        BtnTabInvitations.Content = Loc.F("Davetiyeler ({0:N0})", "Invitations ({0:N0})", pendingSent);
    }

    private void ApplyInvitationsFilter()
    {
        int mode = Math.Max(0, CmbInvFilter.SelectedIndex);
        string q = TxtSearch.Text.Trim();
        IEnumerable<InvitationItem> seq = _allInvitations;
        seq = mode switch
        {
            0 => seq.Where(x => x.IsOutgoing && !x.IsConnected && x.Status == InvitationStatus.Pending),
            1 => seq.Where(x => x.IsOutgoing),
            2 => seq.Where(x => !x.IsOutgoing),
            3 => seq.Where(x => x.Status == InvitationStatus.Withdrawn),
            _ => seq
        };
        if (q.Length > 0)
        {
            seq = seq.Where(x =>
                x.PersonName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Message.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.SentAtRaw.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        _filteredInvitations = seq.ToList();
        SetItemsSourcePreservingSort(GridInvitations, _filteredInvitations);
        StatFiltered.Text = _filteredInvitations.Count.ToString("N0");
        ChkInvSelectAll.IsChecked = false;
    }

    private void CmbInvFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || !_showingInvitationsTab) return;
        ApplyInvitationsFilter();
    }

    private void ChkInvSelectAll_Click(object sender, RoutedEventArgs e)
    {
        bool check = ChkInvSelectAll.IsChecked == true;
        foreach (var inv in _filteredInvitations) inv.IsSelected = check;
    }

    private void GridInvitations_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (_closingCts.IsCancellationRequested || !_avatarIndexReady) return;
        if (e.Row.Item is not InvitationItem item || item.AvatarImage != null) return;

        string key = item.Key;
        if (!AvatarCacheService.HasCachedPhoto(_cacheDir, key)) return;
        if (!_avatarLoadingKeys.Add(key)) return;

        _ = LoadInvitationRowAvatarAsync(item, key, _closingCts.Token);
    }

    private async Task LoadInvitationRowAvatarAsync(InvitationItem item, string key, CancellationToken ct)
    {
        try
        {
            var img = await AvatarCacheService.LoadFromDiskAsync(_cacheDir, key, ct);
            if (ct.IsCancellationRequested || img == null) return;
            item.AvatarImage = img;
        }
        catch (OperationCanceledException) { }
        finally { _avatarLoadingKeys.Remove(key); }
    }

    private void GridInvitations_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_withdrawQueueCts != null || _invSyncCts != null) return;
        if (IsInsideCheckBox(Mouse.DirectlyOver as DependencyObject)) return;
        if (GridInvitations.SelectedItems.Count == 1 && GridInvitations.SelectedItem is InvitationItem inv)
        {
            _activeInvitation = inv;
            if (ChkAutoPreview.IsChecked == true && !string.IsNullOrWhiteSpace(inv.ProfileUrl) &&
                _webReady && LinkedInWebView.CoreWebView2 != null)
            {
                _activePreviewItem = null;
                LinkedInWebView.CoreWebView2.Navigate(inv.ProfileUrl);
            }
        }
    }

    private async void BtnImportInvitations_Click(object sender, RoutedEventArgs e)
    {
        if (_db == null) return;
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var dlg = new OpenFileDialog
        {
            Filter = Loc.S(
                "LinkedIn Export ZIP veya Invitations CSV (*.zip;*.csv)|*.zip;*.csv|Tüm Dosyalar (*.*)|*.*",
                "LinkedIn Export ZIP or Invitations CSV (*.zip;*.csv)|*.zip;*.csv|All Files (*.*)|*.*"),
            Title = Loc.S("Davetiyeleri İçe Aktar (ZIP / Invitations.csv)", "Import Invitations (ZIP / Invitations.csv)"),
            InitialDirectory = Directory.Exists(downloads) ? downloads : _dataDir
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var (added, updated) = await _db.ImportInvitationsAsync(dlg.FileName, _closingCts.Token);
            await LoadInvitationsFromDbAsync(_closingCts.Token);
            _showingRemovedTab = false;
            _showingInvitationsTab = true;
            UpdateTabStyles();
            ApplyInvitationsFilter();
            MessageBox.Show(
                Loc.F("{0:N0} yeni davetiye eklendi, {1:N0} mevcut kayıt güncellendi.", "{0:N0} new invitations imported, {1:N0} updated.", added, updated),
                Loc.S("Davetiyeler İçe Aktarıldı", "Invitations Imported"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Davetiye içe aktarma hatası", ex);
            MessageBox.Show(ex.Message, Loc.S("Hata", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnOpenSentPage_Click(object sender, RoutedEventArgs e)
    {
        if (_webReady && LinkedInWebView.CoreWebView2 != null)
        {
            _activePreviewItem = null;
            LinkedInWebView.CoreWebView2.Navigate(SentPageUrl);
        }
        else
        {
            OpenUrl(SentPageUrl);
        }
    }

    private async Task<string> ExecJsAsync(string js) =>
        JsonSerializer.Deserialize<string>(await LinkedInWebView.CoreWebView2.ExecuteScriptAsync(js)) ?? "";

    private async Task EnsureSentPageAsync(CancellationToken token)
    {
        if ((LinkedInWebView.Source?.ToString() ?? "").Contains("invitation-manager/sent", StringComparison.OrdinalIgnoreCase)) return;
        _activePreviewItem = null;
        await NavigateAndWaitAsync(SentPageUrl, token);
        await Task.Delay(3000, token);
    }

    /// <summary>Approximates an absolute date from LinkedIn's relative text ("Sent 3 weeks ago" / "3 hafta önce gönderildi").</summary>
    private static DateTime EstimateSentDate(string text)
    {
        var m = Regex.Match(text.ToLowerInvariant(), @"(\d+)\s*(minute|dakika|hour|saat|day|gün|week|hafta|month|ay|year|yıl)");
        if (!m.Success) return DateTime.Today.AddDays(text.Contains("yesterday", StringComparison.OrdinalIgnoreCase) || text.Contains("dün", StringComparison.OrdinalIgnoreCase) ? -1 : 0);
        int n = int.Parse(m.Groups[1].Value);
        return m.Groups[2].Value switch
        {
            "day" or "gün" => DateTime.Today.AddDays(-n),
            "week" or "hafta" => DateTime.Today.AddDays(-7 * n),
            "month" or "ay" => DateTime.Today.AddMonths(-n),
            "year" or "yıl" => DateTime.Today.AddYears(-n),
            _ => DateTime.Today
        };
    }

    private async Task<(List<InvitationItem> Items, Dictionary<string, string> PhotoUrls)> ScrapeSentInvitationsAsync(CancellationToken token)
    {
        var found = new Dictionary<string, InvitationItem>(StringComparer.Ordinal);
        var photos = new Dictionary<string, string>(StringComparer.Ordinal);
        _activePreviewItem = null;
        if ((LinkedInWebView.Source?.ToString() ?? "").Contains("invitation-manager/sent", StringComparison.OrdinalIgnoreCase))
        {
            await ExecJsAsync("(() => { window.scrollTo(0, 0); return 'ok'; })();");
            await Task.Delay(800, token);
        }
        else
        {
            await NavigateAndWaitAsync(SentPageUrl, token);
            await Task.Delay(3000, token);
        }

        for (int idle = 0, round = 0; round < 400; round++)
        {
            int before = found.Count;
            using (var doc = JsonDocument.Parse(await ExecJsAsync(ScrapeSentJs) is { Length: > 0 } s ? s : "[]"))
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    string slug = el.GetProperty("slug").GetString() ?? "";
                    string name = el.GetProperty("name").GetString() ?? slug;
                    if (slug.Length == 0 && name.Length == 0) continue;
                    string key = slug.Length > 0 ? $"OUTGOING:{slug}" : $"OUTGOING:name:{name.ToLowerInvariant()}";
                    string photo = el.TryGetProperty("photo", out var p) ? p.GetString() ?? "" : "";
                    if (photo.Length > 0) photos[key] = photo;
                    if (found.ContainsKey(key)) continue;
                    var date = EstimateSentDate(el.GetProperty("sent").GetString() ?? "");
                    found[key] = new InvitationItem
                    {
                        Key = key,
                        Direction = "OUTGOING",
                        PersonName = name,
                        ProfileUrl = slug.Length > 0 ? $"https://www.linkedin.com/in/{Uri.EscapeDataString(slug)}/" : "",
                        SentAtRaw = date.ToString("dd.MM.yyyy"),
                        SentTicks = date.Ticks
                    };
                }
            }
            BtnSyncInvitations.Content = Loc.F("Taramayı Durdur ({0})", "Stop Sync ({0})", found.Count);
            idle = found.Count > before ? 0 : idle + 1;
            int maxIdle = found.Count == 0 ? 5 : 3;
            if (idle >= maxIdle) break;
            await ExecJsAsync(LoadMoreSentJs);
            await Task.Delay(1800, token);
        }
        return (found.Values.ToList(), photos);
    }

    private async Task DownloadInvitationPhotosAsync(Dictionary<string, string> photoUrls, CancellationToken token)
    {
        if (photoUrls.Count == 0) return;
        var byKey = _allInvitations.ToDictionary(x => x.Key, StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(6);
        int done = 0, total = photoUrls.Count;
        var tasks = photoUrls.Select(async kv =>
        {
            await gate.WaitAsync(token);
            try
            {
                var img = await AvatarCacheService.DownloadAndCacheAsync(_cacheDir, kv.Key, kv.Value, token);
                if (img != null && byKey.TryGetValue(kv.Key, out var inv))
                    _ = Dispatcher.InvokeAsync(() => inv.AvatarImage = img);
            }
            finally
            {
                gate.Release();
                int c = Interlocked.Increment(ref done);
                if (c % 10 == 0 || c == total)
                    _ = Dispatcher.InvokeAsync(() => BtnSyncInvitations.Content = Loc.F("Fotolar ({0}/{1})", "Photos ({0}/{1})", c, total));
            }
        });
        await Task.WhenAll(tasks);
    }

    private async void BtnSyncInvitations_Click(object sender, RoutedEventArgs e)
    {
        if (_invSyncCts != null) { _invSyncCts.Cancel(); return; }
        if (_db == null || !_webReady || LinkedInWebView.CoreWebView2 == null || _withdrawQueueCts != null || _removeQueueCts != null) return;

        _invSyncCts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
        BtnSyncInvitations.Content = Loc.S("Taramayı Durdur", "Stop Sync");
        try
        {
            var (live, photoUrls) = await ScrapeSentInvitationsAsync(_invSyncCts.Token);
            if (live.Count == 0)
            {
                MessageBox.Show(
                    Loc.S("Gönderilenler sayfasında bekleyen davetiye bulunamadı (veya LinkedIn oturumu açık değil).", "No pending sent invitations found (or you are not signed in to LinkedIn)."),
                    Loc.S("Bilgi", "Info"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var (added, closed) = await _db.SyncLiveSentInvitationsAsync(live, _closingCts.Token);
            await LoadInvitationsFromDbAsync(_closingCts.Token);
            CmbInvFilter.SelectedIndex = 0;
            ApplyInvitationsFilter();
            if (photoUrls.Count > 0)
                await DownloadInvitationPhotosAsync(photoUrls, _invSyncCts.Token);
            MessageBox.Show(
                Loc.F("{0:N0} bekleyen davetiye bulundu ({1:N0} yeni, {2:N0} foto indirildi). Artık listede olmayan {3:N0} kayıt kapatıldı.",
                      "{0:N0} pending invitations found ({1:N0} new, {2:N0} photos cached). {3:N0} no longer listed were closed.", live.Count, added, photoUrls.Count, closed),
                Loc.S("Senkronizasyon Tamamlandı", "Sync Completed"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Davetiye senkronizasyon hatası", ex);
            MessageBox.Show(ex.Message, Loc.S("Hata", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _invSyncCts.Dispose();
            _invSyncCts = null;
            BtnSyncInvitations.Content = Loc.S("LinkedIn'den Senkronize Et", "Sync from LinkedIn");
        }
    }

    /// <summary>Clicks the card's Withdraw button on the Sent page, loading more cards until found.</summary>
    private async Task<bool> ClickWithdrawOnSentPageAsync(string slug, string personName, CancellationToken token)
    {
        await EnsureSentPageAsync(token);
        string js = WithdrawOnSentPageJs
            .Replace("__SLUG__", JsonSerializer.Serialize(slug))
            .Replace("__NAME__", JsonSerializer.Serialize(personName));
        for (int i = 0; i < 15; i++)
        {
            if (await ExecJsAsync(js) == "clicked") return true;
            await ExecJsAsync(LoadMoreSentJs);
            await Task.Delay(1500, token);
        }
        return false;
    }

    private async Task<(bool Success, string Message)> WithdrawInvitationInWebViewAsync(InvitationItem inv, CancellationToken token)
    {
        if (!_webReady || LinkedInWebView.CoreWebView2 == null)
            return (false, Loc.S("WebView2 hazır değil.", "WebView2 is not ready."));

        try
        {
            _activePreviewItem = null;
            _activeInvitation = inv;
            string slug = CsvService.NormalizeProfileSlug(inv.ProfileUrl);
            if (!string.IsNullOrWhiteSpace(inv.ProfileUrl))
            {
                string currentSlug = CsvService.NormalizeProfileSlug(LinkedInWebView.Source?.ToString());
                if (slug.Length == 0 || !slug.Equals(currentSlug, StringComparison.OrdinalIgnoreCase))
                {
                    await NavigateAndWaitAsync(inv.ProfileUrl, token);
                    await Task.Delay(2200, token);
                }
                if (await ExecJsAsync(ClickPendingButtonJs) != "clicked")
                {
                    await Task.Delay(1000, token);
                    if (await ExecJsAsync(ClickPendingButtonJs) != "clicked")
                        return (false, Loc.S("'Beklemede / Pending' butonu bulunamadı (zaten geri alınmış veya kabul edilmiş olabilir).", "'Pending' button not found (already withdrawn or accepted)."));
                }
            }
            else if (!await ClickWithdrawOnSentPageAsync(slug, inv.PersonName, token))
            {
                return (false, Loc.S("Gönderilenler sayfasında kişi bulunamadı ve profil URL'si eksik.", "Invitation not found on Sent page and profile URL is missing."));
            }

            await Task.Delay(900, token);
            string modalRes = await ExecJsAsync(ConfirmWithdrawModalJs);
            if (modalRes != "confirmed")
            {
                await Task.Delay(800, token);
                modalRes = await ExecJsAsync(ConfirmWithdrawModalJs);
            }
            if (modalRes != "confirmed")
                return (false, Loc.S("Onay penceresinde 'Geri al / Withdraw' butonu bulunamadı.", "'Withdraw' confirm button not found in modal."));

            // Wait for LinkedIn's withdraw POST to settle, then reload profile to verify server actually applied it.
            await Task.Delay(1500, token);
            if (!string.IsNullOrWhiteSpace(inv.ProfileUrl))
            {
                await NavigateAndWaitAsync(inv.ProfileUrl, token);
                await Task.Delay(1800, token);
                if (await ExecJsAsync(HasPendingButtonJs) == "pending")
                    return (false, Loc.S(
                        "LinkedIn sunucusu iptali uygulamadı (sayfa yenilenince hâlâ 'Beklemede' görünüyor — LinkedIn hız/günlük sınırına takılmış olabilirsiniz).",
                        "LinkedIn did not apply the withdrawal on the server (still 'Pending' after reload — you may have hit LinkedIn's rate limit)."));
            }

            inv.Status = InvitationStatus.Withdrawn;
            if (_db != null) await _db.UpdateInvitationStatusAsync([inv.Key], InvitationStatus.Withdrawn, token);
            UpdateInvitationsTabLabel();
            return (true, Loc.F("Davetiye geri alındı: {0}", "Invitation withdrawn: {0}", inv.PersonName));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LogError($"Davetiye geri alınamadı ({inv.PersonName})", ex, updateStatus: false);
            return (false, ex.Message);
        }
    }

    private async void BtnWithdrawQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_withdrawQueueCts != null)
        {
            _withdrawQueueCts.Cancel();
            return;
        }

        int maxBatch = ParseClampedInt(TxtQueueLimit, 25, 1, 100);
        var checkedInvs = GridInvitations.Items.OfType<InvitationItem>().Where(x => x.IsSelected && x.IsOutgoing && x.Status == InvitationStatus.Pending).Take(maxBatch).ToList();
        if (checkedInvs.Count == 0)
            checkedInvs = GridInvitations.SelectedItems.OfType<InvitationItem>().Where(x => x.IsOutgoing && x.Status == InvitationStatus.Pending).Take(maxBatch).ToList();

        if (checkedInvs.Count == 0)
        {
            MessageBox.Show(Loc.S("İptal edilecek bekleyen gönderilen davetiye seçin.", "Select pending sent invitations to withdraw."), Loc.S("Bilgi", "Info"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int delayMin = ParseClampedInt(TxtDelayMin, 5, 2, 60);
        int delayMax = ParseClampedInt(TxtDelayMax, 9, delayMin, 120);
        var confirm = MessageBox.Show(
            Loc.F("{0} davetiye sırayla geri alınacak ({1}-{2} sn bekleme). Devam edilsin mi?", "Withdraw {0} invitations sequentially ({1}-{2}s delay)?", checkedInvs.Count, delayMin, delayMax),
            Loc.S("Davetiye İptal Onayı", "Confirm Withdraw"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _withdrawQueueCts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
        var token = _withdrawQueueCts.Token;
        BtnWithdrawQueue.Content = Loc.S("İptali Durdur", "Stop Withdraw");

        int okCount = 0, failCount = 0;
        string lastErr = "";
        try
        {
            for (int i = 0; i < checkedInvs.Count; i++)
            {
                if (token.IsCancellationRequested) break;
                var inv = checkedInvs[i];
                BtnWithdrawQueue.Content = Loc.F("İptali Durdur ({0}/{1})", "Stop Withdraw ({0}/{1})", i + 1, checkedInvs.Count);
                var (ok, msg) = await WithdrawInvitationInWebViewAsync(inv, token);
                if (ok) { okCount++; inv.IsSelected = false; }
                else
                {
                    failCount++;
                    lastErr = $"{inv.PersonName}: {msg}";
                    if (msg.Contains("sunucusu", StringComparison.OrdinalIgnoreCase) || msg.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
                        break; // Stop immediately when LinkedIn stops applying withdrawals
                }
                ApplyInvitationsFilter();
                if (i + 1 < checkedInvs.Count && !token.IsCancellationRequested)
                    await Task.Delay(Random.Shared.Next(delayMin * 1000, delayMax * 1000 + 1), token);
            }
            if (failCount > 0)
            {
                MessageBox.Show(
                    Loc.F("{0} davetiye geri alındı, {1} başarısız.\nSon hata: {2}", "{0} withdrawn, {1} failed.\nLast error: {2}", okCount, failCount, lastErr),
                    Loc.S("İptal Kuyruğu Tamamlandı", "Withdraw Queue Finished"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _withdrawQueueCts.Dispose();
            _withdrawQueueCts = null;
            BtnWithdrawQueue.Content = Loc.S("Seçilenleri İptal Et", "Withdraw Selected");
        }
    }

    private void StatCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _pressedStatCard = sender;

    private bool ConsumeStatClick(object sender)
    {
        bool matched = ReferenceEquals(_pressedStatCard, sender);
        _pressedStatCard = null;
        return matched && !_isInitializing;
    }

    private void StatActive_Click(object sender, MouseButtonEventArgs e)
    {
        if (!ConsumeStatClick(sender)) return;
        _isInitializing = true;
        _showingRemovedTab = false;
        _showingInvitationsTab = false;
        CmbStatus.SelectedIndex = 0;
        _isInitializing = false;
        ClearCheckedItems();
        _ = ApplyFiltersAndStatsAsync();
    }

    private void StatRemoved_Click(object sender, MouseButtonEventArgs e)
    {
        if (!ConsumeStatClick(sender)) return;
        _showingRemovedTab = true;
        _showingInvitationsTab = false;
        ClearCheckedItems();
        _ = ApplyFiltersAndStatsAsync();
    }

    private void StatKeep_Click(object sender, MouseButtonEventArgs e)
    {
        if (!ConsumeStatClick(sender)) return;
        FilterByStatStatus(2);
    }

    private void StatReview_Click(object sender, MouseButtonEventArgs e)
    {
        if (!ConsumeStatClick(sender)) return;
        FilterByStatStatus(3);
    }

    private void StatRemove_Click(object sender, MouseButtonEventArgs e)
    {
        if (!ConsumeStatClick(sender)) return;
        FilterByStatStatus(4);
    }

    private void FilterByStatStatus(int statusIndex)
    {
        _isInitializing = true;
        _showingRemovedTab = false;
        _showingInvitationsTab = false;
        CmbStatus.SelectedIndex = statusIndex;
        _isInitializing = false;
        ClearCheckedItems();
        _ = ApplyFiltersAndStatsAsync();
        string label = CmbStatus.SelectedItem as string ?? "";
    }

    private void ChkSelectAll_Click(object sender, RoutedEventArgs e)
    {
        bool check = ChkSelectAll.IsChecked == true;
        foreach (var item in _filteredItems)
            item.IsSelected = check;
        UpdateSelectionCount();
    }

    private void RowCheckBox_Click(object sender, RoutedEventArgs e) => UpdateSelectionCount();

    private void ClearCheckedItems()
    {
        foreach (var item in _allItems)
        {
            if (item.IsSelected) item.IsSelected = false;
        }
        ChkSelectAll.IsChecked = false;
    }

    private void UpdateSelectionCount()
    {
        int checkedCount = 0;
        foreach (var item in _filteredItems)
        {
            if (item.IsSelected) checkedCount++;
        }

        TxtSelectedCount.Text = checkedCount > 0
            ? Loc.F("İşaretli: {0:N0}", "Checked: {0:N0}", checkedCount)
            : Loc.F("Seçili: {0:N0}", "Selected: {0:N0}", GridConnections.SelectedItems.Count);

        ChkSelectAll.IsChecked = _filteredItems.Count > 0 && checkedCount == _filteredItems.Count;
    }

    private List<ConnectionItem> GetSelectedItems()
    {
        var checkedItems = _filteredItems.Where(x => x.IsSelected).ToList();
        return checkedItems.Count > 0
            ? checkedItems
            : GridConnections.SelectedItems.OfType<ConnectionItem>().ToList();
    }

    private async Task SetSelectedStatusAsync(ConnectionStatus status, string label)
    {
        var selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            return;
        }

        try
        {
            PushUndo($"Durum -> {label}", selected);

            foreach (var item in selected)
            {
                item.Status = status;
                if (status != ConnectionStatus.Removed) item.RemovedAt = "";
                item.IsSelected = false;
            }

            if (_db != null) await _db.UpdateItemsAsync(selected, _closingCts.Token);
            await ApplyFiltersAndStatsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Durum güncellenemedi", ex);
        }
    }

    private void BtnMarkKeep_Click(object sender, RoutedEventArgs e) => _ = SetSelectedStatusAsync(ConnectionStatus.Keep, "Kalsın");
    private void BtnMarkReview_Click(object sender, RoutedEventArgs e) => _ = SetSelectedStatusAsync(ConnectionStatus.Review, "İncele");
    private void BtnMarkRemove_Click(object sender, RoutedEventArgs e) => _ = SetSelectedStatusAsync(ConnectionStatus.Remove, "Silinecek");
    private void BtnMarkClear_Click(object sender, RoutedEventArgs e) => _ = SetSelectedStatusAsync(ConnectionStatus.Unmarked, "İşaretsiz");

    private async void BtnRestoreActive_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems().Where(x => x.Status == ConnectionStatus.Removed).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        try
        {
            PushUndo("Aktife Geri Al", selected);

            foreach (var item in selected)
            {
                item.Status = ConnectionStatus.Unmarked;
                item.RemovedAt = "";
                item.IsSelected = false;
            }

            if (_db != null) await _db.UpdateItemsAsync(selected, _closingCts.Token);
            await ApplyFiltersAndStatsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Aktife geri alma hatası", ex);
        }
    }

    private async void BtnDeletePermanent_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            return;
        }

        var confirm = MessageBox.Show(
            $"Seçili {selected.Count:N0} kişi SQLite veritabanından (connections.db) kalıcı olarak silinecek ve bir daha görünmeyecek.\n\nDevam etmek istiyor musunuz?",
            "Veritabanından Kalıcı Sil",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            if (_db != null) await _db.DeleteItemsAsync(selected, _closingCts.Token);

            var deletedSet = selected.ToHashSet();
            var current = _allItems;
            _allItems = await Task.Run(() => current.Where(x => !deletedSet.Contains(x)).ToList(), _closingCts.Token);
            PruneDeletedFromUndo(deletedSet);

            foreach (var item in selected)
            {
                if (item.AvatarImage != null) item.AvatarImage = null;
            }

            var deletedKeys = selected.Select(x => x.Key).ToList();
            string cacheDir = _cacheDir;
            await Task.Run(() => AvatarCacheService.DeleteCachedPhotos(cacheDir, deletedKeys));

            await RefreshGroupComboAsync(_closingCts.Token);
            await RefreshLocationComboAsync(_closingCts.Token);
            await ApplyFiltersAndStatsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Silme hatası", ex);
        }
    }

    private async void BtnAssignGroup_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            return;
        }

        try
        {
            string group = CmbAssignGroup.Text.Trim();
            PushUndo($"Grup -> {(string.IsNullOrEmpty(group) ? "(Grupsuz)" : group)}", selected, affectsGroups: true);

            foreach (var item in selected)
            {
                item.Group = group;
                item.IsSelected = false;
            }

            if (_db != null) await _db.UpdateItemsAsync(selected, _closingCts.Token);
            await RefreshGroupComboAsync(_closingCts.Token);
            await ApplyFiltersAndStatsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Grup atama hatası", ex);
        }
    }

    private async void BtnAssignNote_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            return;
        }

        try
        {
            string note = TxtAssignNote.Text.Trim();
            PushUndo("Not Güncelleme", selected);

            foreach (var item in selected)
            {
                item.Note = note;
                item.IsSelected = false;
            }

            if (_db != null) await _db.UpdateItemsAsync(selected, _closingCts.Token);
            UpdateSelectionCount();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("Not ekleme hatası", ex);
        }
    }

    private void BtnOpenProfiles_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedItems().Where(x => !string.IsNullOrWhiteSpace(x.Url)).Take(5).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        foreach (var item in selected)
            OpenUrl(item.Url);

    }

    private void GridConnections_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GridConnections.SelectedItem is ConnectionItem item && !string.IsNullOrWhiteSpace(item.Url))
        {
            if (_webReady && LinkedInWebView.CoreWebView2 != null)
            {
                _activePreviewItem = item;
                LinkedInWebView.CoreWebView2.Navigate(item.Url);
            }
            else
            {
                OpenUrl(item.Url);
            }
        }
    }

    private void GridConnections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionCount();

        if (_lazyScanCts != null || _removeQueueCts != null) return;
        if (IsInsideCheckBox(Mouse.DirectlyOver as DependencyObject)) return;
        if (ChkAutoPreview.IsChecked == true && GridConnections.SelectedItems.Count == 1 &&
            GridConnections.SelectedItem is ConnectionItem item &&
            !string.IsNullOrWhiteSpace(item.Url) && _webReady && LinkedInWebView.CoreWebView2 != null)
        {
            _activePreviewItem = item;
            LinkedInWebView.CoreWebView2.Navigate(item.Url);
        }
    }

    private static bool IsInsideCheckBox(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is CheckBox || (dep is DataGridCell cell && cell.Column?.DisplayIndex == 0)) return true;
            dep = dep is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(dep);
        }
        return false;
    }

    private async Task<bool> NavigateAndWaitAsync(string url, CancellationToken token)
    {
        if (!_webReady || LinkedInWebView.CoreWebView2 == null) return false;
        _navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        LinkedInWebView.CoreWebView2.Navigate(url);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        using var reg = timeoutCts.Token.Register(() => _navTcs.TrySetResult(false));
        return await _navTcs.Task;
    }

    private async Task<(bool Success, string Message)> RemoveConnectionInWebViewAsync(ConnectionItem item, CancellationToken token)
    {
        if (!_webReady || LinkedInWebView.CoreWebView2 == null)
            return (false, "WebView2 hazır değil.");

        try
        {
            string currentUrl = LinkedInWebView.Source?.ToString() ?? "";
            string targetSlug = item.Url.TrimEnd('/').Split('/').LastOrDefault() ?? "";
            if (string.IsNullOrEmpty(targetSlug) || !currentUrl.Contains(targetSlug, StringComparison.OrdinalIgnoreCase))
            {
                _activePreviewItem = item;
                await NavigateAndWaitAsync(item.Url, token);
                await Task.Delay(2200, token);
            }

            string moreRaw = await LinkedInWebView.CoreWebView2.ExecuteScriptAsync(ClickMoreButtonJs);
            string moreRes = JsonSerializer.Deserialize<string>(moreRaw) ?? "";
            if (moreRes != "clicked")
                return (false, "'Daha fazla / …' butonu bulunamadı.");

            await Task.Delay(800, token);

            string removeRaw = await LinkedInWebView.CoreWebView2.ExecuteScriptAsync(ClickRemoveConnectionJs);
            string removeRes = JsonSerializer.Deserialize<string>(removeRaw) ?? "";
            if (removeRes != "clicked")
                return (false, "'Bağlantıyı kaldır' seçeneği bulunamadı (zaten kaldırılmış olabilir).");

            await Task.Delay(700, token);

            string confirmRaw = await LinkedInWebView.CoreWebView2.ExecuteScriptAsync(ConfirmRemoveModalJs);
            string confirmRes = JsonSerializer.Deserialize<string>(confirmRaw) ?? "";
            if (confirmRes == "no_confirm_btn")
                return (false, "Onay penceresinde 'Kaldır' butonu bulunamadı — kişi kaldırılmadı.");

            item.Status = ConnectionStatus.Removed;
            item.RemovedAt = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
            item.AvatarImage = null;
            string cacheDir = _cacheDir;
            string key = item.Key;
            await Task.Run(() => AvatarCacheService.DeleteCachedPhoto(cacheDir, key));
            if (_db != null) await _db.UpdateItemsAsync(new[] { item }, token);
            return (true, $"Bağlantı kaldırıldı ve Kaldırılanlar'a taşındı: {item.FullName}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogError($"Bağlantı kaldırılamadı ({item.FullName})", ex, updateStatus: false);
            return (false, $"Kaldırma sırasında hata oluştu: {ex.Message}");
        }
    }

    private async void BtnRemoveSingle_Click(object sender, RoutedEventArgs e)
    {
        if (_removeQueueCts != null || _withdrawQueueCts != null) return;

        if (_showingInvitationsTab)
        {
            var inv = _activeInvitation ?? (GridInvitations.SelectedItem as InvitationItem);
            if (inv == null)
            {
                MessageBox.Show(Loc.S("Önce listeden bir davetiye seçin.", "Select an invitation first."), Loc.S("Bilgi", "Info"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var cInv = MessageBox.Show(
                Loc.F("{0} kişisine gönderilen davetiyeyi geri almak istiyor musunuz?", "Withdraw sent invitation to {0}?", inv.PersonName),
                Loc.S("Davetiyeyi Geri Al", "Withdraw Invitation"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (cInv != MessageBoxResult.Yes) return;

            BtnRemoveSingle.IsEnabled = false;
            try
            {
                var (ok, msg) = await WithdrawInvitationInWebViewAsync(inv, _closingCts.Token);
                ApplyInvitationsFilter();
                if (!ok) MessageBox.Show(msg, Loc.S("Geri Alma Başarısız", "Withdraw Failed"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException) { }
            finally { BtnRemoveSingle.IsEnabled = true; }
            return;
        }

        var item = _activePreviewItem ?? (GridConnections.SelectedItem as ConnectionItem);
        if (item == null || string.IsNullOrWhiteSpace(item.Url))
        {
            MessageBox.Show("Önce listeden geçerli bir kişi seçin.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"{item.FullName} kişisini LinkedIn bağlantılarınızdan kaldırmak istiyor musunuz?",
            "Bağlantıyı Kaldır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        BtnRemoveSingle.IsEnabled = false;
        try
        {
            var (ok, msg) = await RemoveConnectionInWebViewAsync(item, _closingCts.Token);
            await ApplyFiltersAndStatsAsync();
            if (!ok)
                MessageBox.Show(msg, "Kaldırma Başarısız", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) { }
        finally
        {
            BtnRemoveSingle.IsEnabled = true;
        }
    }

    private static int ParseClampedInt(TextBox box, int fallback, int min, int max)
    {
        int value = int.TryParse(box.Text.Trim(), out int parsed) ? parsed : fallback;
        value = Math.Clamp(value, min, max);
        string text = value.ToString();
        if (box.Text != text) box.Text = text;
        return value;
    }

    private async void BtnRemoveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_removeQueueCts != null)
        {
            _removeQueueCts.Cancel();
            return;
        }

        if (!_webReady || LinkedInWebView.CoreWebView2 == null)
        {
            MessageBox.Show("WebView2 henüz hazır değil.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int maxBatch = ParseClampedInt(TxtQueueLimit, 25, 1, 100);
        int minDelaySec = ParseClampedInt(TxtDelayMin, 5, 1, 60);
        int maxDelaySec = ParseClampedInt(TxtDelayMax, 9, minDelaySec, 120);

        var source = _allItems;
        var queue = await Task.Run(() => source
            .Where(x => x.Status == ConnectionStatus.Remove && !string.IsNullOrWhiteSpace(x.Url))
            .Take(maxBatch)
            .ToList());

        if (queue.Count == 0)
        {
            MessageBox.Show("Listede 'Silinecek' olarak işaretlenmiş aktif kişi yok.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"'{queue.Count}' kişi (oturum limiti: {maxBatch}) LinkedIn'den sırayla kaldırılacak.\n" +
            $"Her işlem arasında {minDelaySec}-{maxDelaySec} saniye rastgele bekleme uygulanır.\n\nDevam etmek istiyor musunuz?",
            "Toplu Bağlantı Kaldırma Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _lazyScanCts?.Cancel();
        _removeQueueCts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
        var token = _removeQueueCts.Token;
        BtnRemoveQueue.Content = "Kuyruğu Durdur";
        BtnRemoveQueue.Background = DangerActiveBrush;

        int removed = 0;
        int failed = 0;
        try
        {
            for (int i = 0; i < queue.Count; i++)
            {
                if (token.IsCancellationRequested) break;
                var item = queue[i];
                var (ok, msg) = await RemoveConnectionInWebViewAsync(item, token);
                if (ok) removed++; else failed++;
                await ApplyFiltersAndStatsAsync();

                if (i + 1 < queue.Count && !token.IsCancellationRequested)
                {
                    int waitMs = Random.Shared.Next(minDelaySec * 1000, maxDelaySec * 1000 + 1);
                    await Task.Delay(waitMs, token);
                }
            }

        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _removeQueueCts.Dispose();
            _removeQueueCts = null;
            BtnRemoveQueue.Content = "Kuyruğu Kaldır";
            BtnRemoveQueue.Background = RemoveQueueIdleBrush;
        }
    }

    private async void BtnLazyLoadPhotos_Click(object sender, RoutedEventArgs e)
    {
        if (_lazyScanCts != null)
        {
            _lazyScanCts.Cancel();
            return;
        }

        if (!_webReady || LinkedInWebView.CoreWebView2 == null)
        {
            MessageBox.Show("WebView2 henüz hazır değil.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int photoLimit = ParseClampedInt(TxtPhotoLimit, 20, 1, 100);

        List<ConnectionItem> visibleUncached;
        try
        {
            visibleUncached = await GetVisibleUncachedItemsAsync(photoLimit, _closingCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (visibleUncached.Count == 0)
        {
            return;
        }

        _lazyScanCts = CancellationTokenSource.CreateLinkedTokenSource(_closingCts.Token);
        var token = _lazyScanCts.Token;
        BtnLazyLoadPhotos.Content = "Taramayı Durdur";
        BtnLazyLoadPhotos.Background = DangerActiveBrush;

        int done = 0;
        try
        {
            foreach (var item in visibleUncached)
            {
                if (token.IsCancellationRequested) break;
                _activePreviewItem = item;

                await NavigateAndWaitAsync(item.Url, token);
                await Task.Delay(1200, token);
                await ExtractMetadataForItemAsync(item);
                done++;
            }

        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _lazyScanCts.Dispose();
            _lazyScanCts = null;
            BtnLazyLoadPhotos.Content = "Fotoları Yükle";
            BtnLazyLoadPhotos.Background = LazyPhotoIdleBrush;
        }
    }

    private async Task<List<ConnectionItem>> GetVisibleUncachedItemsAsync(int maxCount, CancellationToken ct)
    {
        var scrollViewer = FindVisualChild<ScrollViewer>(GridConnections);
        int startIndex = scrollViewer != null ? Math.Max(0, (int)scrollViewer.VerticalOffset) : 0;

        var candidates = new List<ConnectionItem>();
        int total = GridConnections.Items.Count;
        for (int i = startIndex; i < total && candidates.Count < maxCount * 4; i++)
        {
            if (GridConnections.Items[i] is ConnectionItem item &&
                item.Status != ConnectionStatus.Removed &&
                item.AvatarImage == null &&
                !string.IsNullOrWhiteSpace(item.Url))
            {
                candidates.Add(item);
            }
        }

        string cacheDir = _cacheDir;
        return await Task.Run(() =>
        {
            var result = new List<ConnectionItem>(maxCount);
            foreach (var item in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!AvatarCacheService.HasCachedPhoto(cacheDir, item.Key))
                {
                    result.Add(item);
                    if (result.Count >= maxCount) break;
                }
            }
            return result;
        }, ct);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var found = FindVisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }

    private void BtnWebHome_Click(object sender, RoutedEventArgs e)
    {
        if (_webReady && LinkedInWebView.CoreWebView2 != null)
            LinkedInWebView.CoreWebView2.Navigate("https://www.linkedin.com/feed/");
    }

    private async void BtnExtractNow_Click(object sender, RoutedEventArgs e)
    {
        if (_showingInvitationsTab && _activeInvitation != null)
            await ExtractPhotoForInvitationAsync(_activeInvitation);
        else if (_activePreviewItem != null)
            await ExtractMetadataForItemAsync(_activePreviewItem);
    }

    private void BtnResetFilters_Click(object sender, RoutedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _isInitializing = true;
        TxtSearch.Text = "";
        CmbYear.SelectedIndex = 0;
        CmbStatus.SelectedIndex = 0;
        CmbGroup.SelectedIndex = 0;
        CmbLocation.SelectedIndex = 0;
        CmbInteraction.SelectedIndex = 0;
        _isInitializing = false;
        _ = ApplyFiltersAndStatsAsync();
    }

    private async void BtnImportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_db == null) return;
        var dlg = new OpenFileDialog
        {
            Filter = "CSV Dosyaları (*.csv)|*.csv|Tüm Dosyalar (*.*)|*.*",
            Title = "SQLite'a İçe Aktarılacak Connections.csv Seçin"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var (added, existing) = await _db.ImportFromCsvAsync(dlg.FileName, _closingCts.Token);
            await LoadFromDatabaseAsync(_closingCts.Token);
            MessageBox.Show(
                $"{added:N0} yeni kayıt SQLite veritabanına eklendi.\n{existing:N0} mevcut kayıt (grup/not/kaldırılan durumları) korundu.",
                "CSV İçe Aktarma",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("CSV içe aktarma hatası", ex);
        }
    }

    private void BtnLinkedInRegionSearch_Click(object sender, RoutedEventArgs e)
    {
        const string url = "https://www.linkedin.com/search/results/people/?network=%5B%22F%22%5D";
        if (_webReady && LinkedInWebView.CoreWebView2 != null)
        {
            _activePreviewItem = null;
            LinkedInWebView.CoreWebView2.Navigate(url);
        }
        else
        {
            OpenUrl(url);
        }
    }

    private async void BtnExportRemove_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Silinecekler Kuyruğu (*.csv)|*.csv|Tüm Bağlantılar - Tam Yedek (*.csv)|*.csv",
            FileName = "remove_queue.csv",
            Title = "CSV Dışa Aktar",
            InitialDirectory = Directory.Exists(_dataDir) ? _dataDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var source = _allItems;
            if (dlg.FilterIndex == 2)
            {
                if (source.Count == 0)
                {
                    MessageBox.Show("Dışa aktarılacak kayıt yok.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                await CsvService.ExportAllConnectionsAsync(dlg.FileName, source, _closingCts.Token);
                MessageBox.Show($"{source.Count:N0} kişi '{dlg.FileName}' dosyasına aktarıldı.", "Dışa Aktarma Tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                int count = await Task.Run(() =>
                    source.Count(x => x.Status == ConnectionStatus.Remove && !string.IsNullOrWhiteSpace(x.Url)),
                    _closingCts.Token);

                if (count == 0)
                {
                    MessageBox.Show("Henüz 'Silinecek' olarak işaretlenmiş aktif kişi yok.", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                await CsvService.ExportRemoveQueueAsync(dlg.FileName, source, _closingCts.Token);
                MessageBox.Show($"{count:N0} kişi '{dlg.FileName}' dosyasına aktarıldı.", "Dışa Aktarma Tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("CSV dışa aktarma hatası", ex);
        }
    }

    private async void BtnBackupDb_Click(object sender, RoutedEventArgs e)
    {
        if (_db == null)
        {
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "SQLite Veritabanı (*.db)|*.db|Tüm Dosyalar (*.*)|*.*",
            FileName = $"connections_backup_{DateTime.Now:yyyyMMdd_HHmm}.db",
            Title = "SQLite Veritabanını Yedekle",
            InitialDirectory = Directory.Exists(_dataDir) ? _dataDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            await _db.BackupDatabaseAsync(dlg.FileName, _closingCts.Token);
            MessageBox.Show($"SQLite veritabanı başarıyla yedeklendi:\n{dlg.FileName}", "DB Yedekleme Tamamlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogError("DB yedekleme hatası", ex);
            MessageBox.Show($"Yedekleme başarısız:\n{ex.Message}", "Yedekleme Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogError("Tarayıcı açılamadı", ex);
        }
    }
}
