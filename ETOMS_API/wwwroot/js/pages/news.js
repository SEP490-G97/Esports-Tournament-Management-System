// Trang Tin tức: tin ETOMS (Admin đăng) + tin esports từ RSS các báo (NewsController / NewsFeedService).
// Bấm tin nào cũng mở TRANG ĐỌC RIÊNG trên ETOMS (?id= tin ETOMS, ?ext= tin báo). Tin báo chỉ có tiêu đề, ảnh, tóm tắt do
// báo cung cấp qua RSS + nút đọc toàn bài trên trang báo (toàn văn thuộc bản quyền báo gốc, không chép về).
// Lọc theo game (?game=VAL, banner đổi theo game), nguồn, khoảng ngày và từ khóa; phân trang số.
(function () {
    // 11 tin/trang: tin đầu là thẻ lớn chiếm 2 ô → đúng 12 ô, chia đều cho lưới 2, 3 hoặc 4 cột (không còn ô lẻ).
    var state = { source: 'all', game: 'all', range: 'all', from: '', to: '', q: '', page: 1, pageSize: 11, total: 0, reading: false };
    var games = [];
    var esc = function (s) { return Ui.escapeHtml(s == null ? '' : String(s)); };
    var el = function (id) { return document.getElementById(id); };

    // Màu chủ đạo từng game cho banner khi game chưa có ảnh nền riêng.
    var ACCENT = { LOL: '#c8aa6e', VAL: '#ff4655', LQM: '#f5b51b', PUM: '#f2a900', LMTC: '#3fb4ff', FCO: '#00d26a' };

    function fmtDate(iso) {
        var d = Ui.parseUtc ? Ui.parseUtc(iso) : (iso ? new Date(/Z$/.test(iso) ? iso : iso + 'Z') : null);
        return d && !isNaN(d.getTime()) ? d.toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit', year: 'numeric' }) : '';
    }
    function ymd(d) { return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0'); }
    function gameOf(code) { return games.filter(function (g) { return g.code === code; })[0] || null; }
    function cssUrl(u) { return "url('" + String(u).replace(/'/g, '%27') + "')"; }
    function hueOf(s) { s = String(s || ''); var h = 0; for (var k = 0; k < s.length; k++) h = (h * 31 + s.charCodeAt(k)) >>> 0; return h % 4; }

    // ---------- Cột phải: tin nổi bật (tin ghim lên trước), giải đang diễn ra, giải sắp khởi tranh — dữ liệu thật ----------
    function sideEmpty(icon, text) {
        return '<div class="ha-empty"><i class="ti ' + icon + '" aria-hidden="true"></i><span>' + esc(text) + '</span></div>';
    }
    function shortDate(iso) {
        var d = Ui.parseUtc(iso);
        if (!d || isNaN(d.getTime())) return '';
        return String(d.getDate()).padStart(2, '0') + '/' + String(d.getMonth() + 1).padStart(2, '0');
    }
    function tourRow(t, sub) {
        return '<a class="ha-reg" href="/bracket/view.html?id=' + Number(t.tournamentId) + '">' +
            '<span class="ha-reg-game">' + esc(t.game) + '</span>' +
            '<span class="ha-reg-name">' + esc(t.name) + '</span>' +
            '<span class="ha-reg-meta"><span>' + Number(t.teams) + '/' + Number(t.maxTeams) + ' đội</span><span>' + esc(sub) + '</span></span></a>';
    }
    async function loadSide() {
        var hot = el('news-hot'), tours = el('news-tours'), up = el('news-upcoming');
        if (!hot) return;
        var res = await Promise.all([
            Api.get('/api/news?page=1&pageSize=8').catch(function () { return null; }),
            Api.get('/api/tournaments?state=ONGOING&pageSize=4').catch(function () { return null; }),
            Api.get('/api/tournaments?state=REGISTRATION&sort=START&pageSize=8').catch(function () { return null; })
        ]);
        var items = ((res[0] && res[0].items) || []).filter(function (n) { return n.readerUrl; });
        items.sort(function (a, b) { return (b.isPinned ? 1 : 0) - (a.isPinned ? 1 : 0); });
        hot.innerHTML = items.length ? '<ol class="nl-hot">' + items.slice(0, 5).map(function (n, i) {
            return '<li><a href="' + esc(n.readerUrl) + '"><span class="nl-hot-no">' + (i + 1) + '</span><span class="nl-hot-t">' + esc(n.title) + '</span>' +
                '<span class="nl-hot-m">' + esc(n.sourceName) + (n.publishedAt ? ' · ' + esc(shortDate(n.publishedAt)) : '') + (n.isPinned ? ' · Ghim' : '') + '</span></a></li>';
        }).join('') + '</ol>' : sideEmpty('ti-news-off', 'Chưa có tin nào.');
        var on = (res[1] && res[1].data && res[1].data.items) || [];
        tours.innerHTML = on.length ? '<div class="ha-list">' + on.map(function (t) { return tourRow(t, t.formatLabel || ''); }).join('') + '</div>'
            : sideEmpty('ti-tournament', 'Chưa có giải nào đang diễn ra.');
        var now = Date.now();
        var next = ((res[2] && res[2].data && res[2].data.items) || []).filter(function (t) { var d = Ui.parseUtc(t.startAt); return d && d.getTime() > now; }).slice(0, 4);
        up.innerHTML = next.length ? '<div class="ha-list">' + next.map(function (t) { return tourRow(t, 'Khai mạc ' + shortDate(t.startAt)); }).join('') + '</div>'
            : sideEmpty('ti-calendar-off', 'Chưa có giải nào sắp khởi tranh.');
    }

    function card(n, lead) {
        var url = n.readerUrl;
        if (!url) return '';
        var img = Ui.safeUrl(n.imageUrl);
        var g = gameOf(n.gameCode);
        // Tin không có ảnh: bìa chữ riêng từng tin (màu nền theo tin, logo game nếu có, tên nguồn) — không lặp một ảnh mẫu.
        var cover = img ? '<div class="news-card-img" style="background-image:' + esc(cssUrl(img)) + '"></div>'
            : '<div class="news-card-img news-ph news-ph-' + hueOf(n.title) + '"' + (g ? ' style="--ph-accent:' + (ACCENT[g.code] || 'var(--primary)') + '"' : '') + '>' +
              (g && g.logoUrl ? '<img class="news-ph-logo" src="' + esc(g.logoUrl) + '" alt="" loading="lazy">' : '') +
              '<span class="news-ph-src">' + esc(n.sourceName || 'ETOMS') + '</span></div>';
        return '<a class="news-card' + (lead ? ' news-card-lead' : '') + '" href="' + esc(url) + '">' + cover +
            '<div class="news-card-body">' +
            '<div class="news-card-meta"><span class="badge ' + (n.isInternal ? 'badge-active' : 'badge-soft') + '">' + esc(n.sourceName) + '</span>' +
            (g ? '<span class="badge badge-soft">' + esc(g.title) + '</span>' : '') +
            (n.isPinned ? '<span class="badge badge-gold">Ghim</span>' : '') + '<span>' + esc(fmtDate(n.publishedAt)) + '</span></div>' +
            '<h3>' + esc(n.title) + '</h3>' +
            (n.summary ? '<p>' + esc(n.summary) + '</p>' : '') +
            '<span class="news-card-more">Đọc tin →</span>' +
            '</div></a>';
    }

    // Ảnh nền banner theo game, phải NÉT (góp ý 23/11: nền nhòe "mờ tịt"): 1) ảnh banner riêng của game (Game.BannerUrl /
    // images/games/banners/<mã>.jpg); 2) ảnh bài tin mới nhất về game đó (ảnh thật, đổi theo tin); 3) game chưa có tin →
    // logo nét đặt bên phải trên nền màu của game. Nhớ ảnh theo game để sang trang 2, 3 không đổi nền.
    var heroPhoto = {};
    function renderHero(items) {
        var g = gameOf(state.game);
        var hero = el('news-hero'), bg = el('news-hero-bg'), logo = el('news-hero-logo');
        hero.style.setProperty('--news-accent', g ? (ACCENT[g.code] || '#7c5cff') : '#7c5cff');
        var key = g ? g.code : 'all';
        if (!heroPhoto[key] && g) {
            var withImg = (items || []).filter(function (n) { return n.gameCode === g.code && Ui.safeUrl(n.imageUrl); })[0];
            if (withImg) heroPhoto[key] = Ui.safeUrl(withImg.imageUrl);
        }
        var photo = g ? (g.bannerUrl || heroPhoto[key]) : '/images/hero.jpg';
        hero.classList.toggle('is-logo', !photo);
        bg.style.backgroundImage = cssUrl(photo || (g && g.logoUrl) || '/images/hero.jpg');
        if (g && g.logoUrl) { logo.src = g.logoUrl; logo.hidden = false; } else { logo.hidden = true; logo.removeAttribute('src'); }
        el('news-hero-title').textContent = g ? 'Tin tức ' + g.title : 'Tin tức esports';
        el('news-hero-sub').textContent = g ? 'Tin mới nhất về ' + g.title + ' từ ETOMS và các trang báo thể thao điện tử.'
            : 'Tin của ETOMS và tin thể thao điện tử mới nhất từ các trang báo.';
        // Game nhiều tin lên trước; danh sách dài thì gọn lại sau 9 mục (game đang chọn luôn hiện).
        var ordered = games.slice().sort(function (a, b) { return (Number(b.count) || 0) - (Number(a.count) || 0); });
        var at = ordered.findIndex(function (x) { return x.code === state.game; });
        if (at > 7) ordered.unshift(ordered.splice(at, 1)[0]);
        el('news-games').innerHTML = [{ code: 'all', title: 'Tất cả' }].concat(ordered).map(function (x) {
            var on = x.code === state.game;
            return '<button type="button" class="news-game-tab' + (on ? ' active' : '') + '" data-game="' + esc(x.code) + '" aria-pressed="' + on + '">' +
                (x.logoUrl ? '<img src="' + esc(x.logoUrl) + '" alt="" loading="lazy">' : '') + esc(x.title) +
                (x.code !== 'all' && x.count ? ' <small>' + Number(x.count) + '</small>' : '') + '</button>';
        }).join('');
        var nav = el('news-games'), more = nav.nextElementSibling;
        if (more && more.classList.contains('news-games-more')) more.remove();
        Ui.limitList(nav, 9);
        if (nav.nextElementSibling && nav.nextElementSibling !== more) nav.nextElementSibling.classList.add('news-games-more');
    }

    function renderSources(sources) {
        var sel = el('news-source');
        sel.innerHTML = '<option value="all">Tất cả nguồn</option>' + sources.map(function (s) {
            return '<option value="' + esc(s.key) + '"' + (s.key === state.source ? ' selected' : '') + '>' + esc(s.name) + (s.ok ? '' : ' (tạm lỗi)') + '</option>';
        }).join('');
        var down = sources.filter(function (s) { return !s.ok; }).map(function (s) { return s.name; });
        // chỉ báo khi có nguồn tạm lỗi (không để dòng ghi chú cố định)
        el('news-note').textContent = down.length ? 'Tạm chưa lấy được tin từ: ' + down.join(', ') + '.' : '';
        el('news-note').hidden = !down.length;
    }

    function filtersActive() { return state.source !== 'all' || state.range !== 'all' || state.q !== ''; }

    function syncUrl() {
        var p = new URLSearchParams(location.search);
        if (state.game === 'all') p.delete('game'); else p.set('game', state.game);
        var s = p.toString();
        history.replaceState(null, '', location.pathname + (s ? '?' + s : ''));
    }

    async function load(quiet) {   // quiet: làm mới ngầm (thời gian thực) — không chớp "Đang tải"
        Ui.clearAlert(el('news-flash'));
        if (!quiet) el('news-list').innerHTML = '<div class="card-etoms"><div class="empty"><h3>Đang tải tin…</h3></div></div>';
        try {
            var qs = new URLSearchParams({ source: state.source, game: state.game, page: state.page, pageSize: state.pageSize });
            if (state.q) qs.set('q', state.q);
            if (state.from) qs.set('from', state.from);
            if (state.to) qs.set('to', state.to);
            var res = await Api.get('/api/news?' + qs.toString());
            games = res.games || [];
            state.total = res.total;
            renderHero(res.items);
            renderSources(res.sources || []);
            var items = res.items || [];
            var lead = items.length > 1;
            el('news-list').innerHTML = items.length ? items.map(function (n, i) { return card(n, lead && i === 0); }).join('')
                : '<div class="card-etoms news-empty"><div class="empty"><h3>Chưa có tin phù hợp</h3><p>Thử game, nguồn, khoảng ngày hoặc từ khóa khác.</p></div></div>';
            var pages = Math.max(1, Math.ceil(state.total / state.pageSize));
            el('news-count').textContent = state.total ? state.total + ' tin' + (pages > 1 ? ' · trang ' + state.page + '/' + pages : '') : '';
            el('news-pager').innerHTML = Ui.pagerHtml(state.page, pages);
            el('news-reset').hidden = !filtersActive();
        } catch (err) {
            el('news-list').innerHTML = '';
            Ui.showAlert(el('news-flash'), 'danger', err.message || 'Không tải được tin tức.');
        }
    }
    function reload() { state.page = 1; syncUrl(); load(); }

    function setRange(range) {
        state.range = range;
        document.querySelectorAll('[data-range]').forEach(function (b) { b.classList.toggle('active', b.dataset.range === range); });
        el('news-custom-range').hidden = range !== 'custom';
        var today = new Date();
        if (range === 'all') { state.from = state.to = ''; }
        else if (range === 'today') { state.from = state.to = ymd(today); }
        else if (range === '7' || range === '30') {
            var start = new Date(today); start.setDate(start.getDate() - (Number(range) - 1));
            state.from = ymd(start); state.to = ymd(today);
        } else {
            state.from = el('news-from').value; state.to = el('news-to').value;
        }
    }

    // Ô ngày: không chọn được ngày tương lai, "đến ngày" không trước "từ ngày" (báo ngay khi chọn).
    function onCustomDate() {
        var f = el('news-from'), t = el('news-to');
        t.min = f.value || '';
        f.max = t.value || ymd(new Date());
        if (f.value && t.value && f.value > t.value) {
            Ui.showAlert(el('news-flash'), 'warning', 'Ngày bắt đầu phải trước hoặc bằng ngày kết thúc.');
            return;
        }
        setRange('custom');
        reload();
    }

    // ================= TRANG ĐỌC TIN (?id= tin ETOMS, ?ext= tin báo) =================
    // Bố cục báo chí: đường dẫn → chủ đề, tiêu đề, tác giả/nguồn, ngày, thời gian đọc, chia sẻ → ảnh lớn có chú thích →
    // nội dung → chủ đề, chia sẻ, tin trước/sau → tin liên quan. Cột phải: tin mới nhất, giải đang diễn ra, đang mở đăng ký.
    // Chỉ dùng dữ liệu API sẵn có; ảnh bài không có thì dùng ảnh banner thật của tựa game (Game.BannerUrl), không ảnh mẫu.
    var latestNews = [];
    function readMinutes(text) {
        var words = String(text || '').replace(/<[^>]+>/g, ' ').trim().split(/\s+/).filter(Boolean).length;
        return Math.max(1, Math.round(words / 200));
    }
    function thumb(n) {
        var img = Ui.safeUrl(n.imageUrl), g = gameOf(n.gameCode);
        if (img) return '<span class="nr-thumb" style="background-image:' + esc(cssUrl(img)) + '"></span>';
        return '<span class="nr-thumb news-ph news-ph-' + hueOf(n.title) + '">' + (g && g.logoUrl ? '<img src="' + esc(g.logoUrl) + '" alt="" loading="lazy">' : '<i class="ti ti-news" aria-hidden="true"></i>') + '</span>';
    }
    function sideNews(list) {
        return list.length ? '<div class="nr-mini">' + list.map(function (n) {
            return '<a class="nr-mini-item" href="' + esc(n.readerUrl) + '">' + thumb(n) +
                '<span class="nr-mini-t"><span class="nr-mini-title">' + esc(n.title) + '</span>' +
                '<span class="nr-mini-meta">' + esc(n.sourceName || '') + (n.publishedAt ? ' · ' + esc(shortDate(n.publishedAt)) : '') + '</span></span></a>';
        }).join('') + '</div>' : sideEmpty('ti-news-off', 'Chưa có tin nào khác.');
    }
    function shareButtons(cls) {
        return '<div class="nr-share ' + (cls || '') + '" role="group" aria-label="Chia sẻ bài viết">' +
            '<button type="button" class="nr-share-btn" data-share="copy" title="Sao chép liên kết" aria-label="Sao chép liên kết"><i class="ti ti-link" aria-hidden="true"></i></button>' +
            '<a class="nr-share-btn" data-share="fb" href="https://www.facebook.com/sharer/sharer.php?u=' + encodeURIComponent(location.href) + '" target="_blank" rel="noopener noreferrer" title="Chia sẻ lên Facebook" aria-label="Chia sẻ lên Facebook"><i class="ti ti-brand-facebook" aria-hidden="true"></i></a>' +
            (navigator.share ? '<button type="button" class="nr-share-btn" data-share="native" title="Chia sẻ" aria-label="Chia sẻ"><i class="ti ti-share" aria-hidden="true"></i></button>' : '') +
            '</div>';
    }
    function wireShare(root, title) {
        root.addEventListener('click', async function (e) {
            var b = e.target.closest('[data-share]');
            if (!b || b.dataset.share === 'fb') return;
            if (b.dataset.share === 'native') { try { await navigator.share({ title: title, url: location.href }); } catch (err) { /* người dùng đóng hộp chia sẻ */ } return; }
            try {
                await navigator.clipboard.writeText(location.href);
                root.querySelectorAll('[data-share="copy"]').forEach(function (x) { x.classList.add('done'); x.title = 'Đã sao chép liên kết'; x.innerHTML = '<i class="ti ti-check" aria-hidden="true"></i>'; });
                setTimeout(function () { root.querySelectorAll('[data-share="copy"]').forEach(function (x) { x.classList.remove('done'); x.title = 'Sao chép liên kết'; x.innerHTML = '<i class="ti ti-link" aria-hidden="true"></i>'; }); }, 2000);
            } catch (err) { window.prompt('Sao chép liên kết bài viết:', location.href); }
        });
    }
    function skeletonReader() {
        return '<div class="nr nr-loading" aria-busy="true"><div class="nr-grid"><div></div><div class="nr-article">' +
            '<div class="ha-skel" style="height:14px;width:30%"></div><div class="ha-skel" style="height:44px;margin-top:16px"></div>' +
            '<div class="ha-skel" style="height:44px;width:70%"></div><div class="ha-skel nr-skel-hero"></div>' +
            '<div class="ha-skel" style="height:14px"></div><div class="ha-skel" style="height:14px"></div><div class="ha-skel" style="height:14px;width:80%"></div>' +
            '</div><div class="nr-side"><div class="ha-skel" style="height:220px"></div></div></div></div>';
    }
    function readerHtml(o) {
        var g = gameOf(o.gameCode);
        var img = Ui.safeUrl(o.imageUrl), banner = g && Ui.safeUrl(g.bannerUrl);
        var heroSrc = img || banner;
        var caption = img ? 'Ảnh: ' + o.sourceName : (banner ? 'Ảnh minh họa: ' + g.title : '');
        var seq = o.sequence || latestNews;   // tin trước/sau: cùng nguồn với tin báo, danh sách mới nhất với tin ETOMS
        var idx = seq.findIndex(function (n) { return n.readerUrl === o.selfUrl; });
        var newer = idx > 0 ? seq[idx - 1] : null, older = idx >= 0 && idx < seq.length - 1 ? seq[idx + 1] : null;
        var who = o.author || o.sourceName || 'ETOMS';
        var pn = function (n, label, cls) {
            return n ? '<a class="nr-pn ' + cls + '" href="' + esc(n.readerUrl) + '"><span class="nr-pn-k">' + label + '</span><span class="nr-pn-t">' + esc(n.title) + '</span></a>' : '<span></span>';
        };
        return '<div class="nr">' +
            '<nav class="nr-crumb" aria-label="Đường dẫn"><a href="/">Trang chủ</a><i class="ti ti-chevron-right" aria-hidden="true"></i><a href="/news/index.html">Tin tức</a>' +
            (g ? '<i class="ti ti-chevron-right" aria-hidden="true"></i><a href="/news/index.html?game=' + encodeURIComponent(g.code) + '">' + esc(g.title) + '</a>' : '') + '</nav>' +
            '<div class="nr-grid">' +
            '<aside class="nr-rail">' + shareButtons('nr-share-v') + '</aside>' +
            '<article class="nr-article">' +
            '<header class="nr-head">' +
            '<div class="nr-tags">' + (g ? '<a class="nr-tag is-game" href="/news/index.html?game=' + encodeURIComponent(g.code) + '">' + (g.logoUrl ? '<img src="' + esc(g.logoUrl) + '" alt="">' : '') + esc(g.title) + '</a>' : '') +
            '<span class="nr-tag">' + esc(o.sourceName) + '</span></div>' +
            '<h1 class="nr-title">' + esc(o.title) + '</h1>' +
            (o.lead ? '<p class="nr-lead">' + esc(o.lead) + '</p>' : '') +
            '<div class="nr-meta"><span class="nr-avatar" aria-hidden="true">' + esc(who.trim().charAt(0).toUpperCase()) + '</span>' +
            '<span class="nr-meta-t"><b>' + esc(who) + '</b><span>' + esc([fmtDate(o.publishedAt), o.minutes + ' phút đọc'].filter(Boolean).join(' · ')) + '</span></span>' +
            shareButtons('nr-share-h') + '</div>' +
            '</header>' +
            (heroSrc ? '<figure class="nr-hero"><img src="' + esc(heroSrc) + '" alt="' + esc(o.title) + '" referrerpolicy="no-referrer">' +
                (caption ? '<figcaption>' + esc(caption) + '</figcaption>' : '') + '</figure>' : '') +
            '<div class="nr-body rulebook-content">' + o.bodyHtml + '</div>' +
            (o.srcUrl ? '<div class="nr-source"><span class="nr-source-ic"><i class="ti ti-news" aria-hidden="true"></i></span>' +
                '<span class="nr-source-t"><b>Đọc toàn bài trên ' + esc(o.sourceName) + '</b>' + (o.srcHost ? '<span>' + esc(o.srcHost) + '</span>' : '') + '</span>' +
                '<a class="btn btn-primary" href="' + esc(o.srcUrl) + '" target="_blank" rel="noopener noreferrer nofollow">Mở bài gốc <i class="ti ti-external-link" aria-hidden="true"></i></a></div>' : '') +
            '<footer class="nr-foot">' +
            '<div class="nr-foot-row"><div class="nr-tags"><span class="nr-foot-k">Chủ đề</span>' +
            (g ? '<a class="nr-tag" href="/news/index.html?game=' + encodeURIComponent(g.code) + '">' + esc(g.title) + '</a>' : '') +
            '<a class="nr-tag" href="/news/index.html">' + esc(o.sourceName) + '</a></div>' + shareButtons('nr-share-h') + '</div>' +
            ((newer || older) ? '<nav class="nr-pns" aria-label="Tin trước và sau">' + pn(older, '← Tin trước đó', 'prev') + pn(newer, 'Tin mới hơn →', 'next') + '</nav>' : '') +
            '<a class="btn btn-ghost" href="/news/index.html' + (g ? '?game=' + encodeURIComponent(g.code) : '') + '"><i class="ti ti-arrow-left" aria-hidden="true"></i> Quay lại danh sách tin</a>' +
            '</footer>' +
            '</article>' +
            '<aside class="nr-side">' +
            '<section class="ha-panel"><header class="ha-head"><h2><i class="ti ti-clock" aria-hidden="true"></i>Tin mới nhất</h2><a href="/news/index.html">Tất cả</a></header><div class="ha-body" id="nr-latest"><div class="ha-skel"></div></div></section>' +
            '<section class="ha-panel"><header class="ha-head"><h2><i class="ti ti-tournament" aria-hidden="true"></i>Giải đang diễn ra</h2><a href="/tournament/index.html?state=ONGOING">Tất cả</a></header><div class="ha-body" id="nr-ongoing"><div class="ha-skel"></div></div></section>' +
            '<section class="ha-panel"><header class="ha-head"><h2><i class="ti ti-clipboard-check" aria-hidden="true"></i>Đang mở đăng ký</h2><a href="/tournament/index.html?state=REGISTRATION">Tất cả</a></header><div class="ha-body" id="nr-reg"><div class="ha-skel"></div></div></section>' +
            '</aside>' +
            '</div>' +
            (o.related.length ? '<section class="nr-related"><div class="sec-head"><h2>Tin liên quan' + (g ? ' về ' + esc(g.title) : '') + '</h2>' +
                '<a class="btn btn-ghost btn-sm" href="/news/index.html' + (g ? '?game=' + encodeURIComponent(g.code) : '') + '">Xem thêm</a></div>' +
                '<div class="news-cards nr-related-cards">' + o.related.map(function (r) { return card(r, false); }).join('') + '</div></section>' : '') +
            '</div>';
    }
    async function fillReaderSide(excludeUrls) {
        var latest = latestNews.filter(function (n) { return excludeUrls.indexOf(n.readerUrl) < 0; }).slice(0, 5);
        el('nr-latest').innerHTML = sideNews(latest);
        var res = await Promise.all([
            Api.get('/api/tournaments?state=ONGOING&pageSize=4').catch(function () { return null; }),
            Api.get('/api/tournaments?state=REGISTRATION&sort=START&pageSize=4').catch(function () { return null; })
        ]);
        var on = (res[0] && res[0].data && res[0].data.items) || [], reg = (res[1] && res[1].data && res[1].data.items) || [];
        el('nr-ongoing').innerHTML = on.length ? '<div class="ha-list">' + on.map(function (t) { return tourRow(t, t.formatLabel || ''); }).join('') + '</div>'
            : sideEmpty('ti-tournament', 'Chưa có giải nào đang diễn ra.');
        el('nr-reg').innerHTML = reg.length ? '<div class="ha-list">' + reg.map(function (t) { return tourRow(t, 'Khai mạc ' + shortDate(t.startAt)); }).join('') + '</div>'
            : sideEmpty('ti-clipboard-off', 'Chưa có giải nào đang mở đăng ký.');
    }
    function showReader(box, o) {
        box.innerHTML = readerHtml(o);
        document.title = o.title + ' · ETOMS';
        wireShare(box, o.title);
        fillReaderSide([o.selfUrl].concat(o.related.map(function (r) { return r.readerUrl; })));
        if (window.gsap && !(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches)) {
            gsap.from(box.querySelectorAll('.nr-head > *, .nr-hero'), { opacity: 0, y: 14, duration: 0.55, stagger: 0.06, ease: 'power3.out', clearProps: 'opacity,transform' });
        }
        window.scrollTo(0, 0);
    }

    async function openArticle(id) {
        var box = el('news-article');
        state.reading = true;
        box.innerHTML = skeletonReader();
        box.hidden = false;
        try {
            var a = await Api.get('/api/news/' + id);
            var body = /<[a-z][\s\S]*>/i.test(a.body || '') ? a.body
                : (a.body || '').split(/\n{2,}|\r\n\r\n/).map(function (p) { return '<p>' + esc(p).replace(/\n/g, '<br>') + '</p>'; }).join('');
            var self = '/news/index.html?id=' + id;
            // ảnh đầu bài đã dùng làm ảnh lớn thì không lặp lại ở đầu nội dung
            var img = Ui.safeUrl(a.imageUrl);
            if (img) body = body.replace(new RegExp('^\\s*(<p>\\s*)?<img[^>]*src="' + img.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '"[^>]*>(\\s*</p>)?'), '');
            var related = latestNews.filter(function (n) { return n.readerUrl !== self; })
                .sort(function (x, y) { return (y.gameCode && y.gameCode === a.gameCode ? 1 : 0) - (x.gameCode && x.gameCode === a.gameCode ? 1 : 0); }).slice(0, 3);
            showReader(box, { title: a.title, sourceName: 'ETOMS', author: a.author, publishedAt: a.publishedAt, gameCode: a.gameCode,
                imageUrl: a.imageUrl, bodyHtml: body, minutes: readMinutes(a.body), selfUrl: self, related: related });
        } catch (err) {
            box.innerHTML = '<div class="empty"><h3>Không tìm thấy bài tin</h3><p>' + esc(err.message || '') + '</p><a class="btn btn-ghost" href="/news/index.html">← Tất cả tin</a></div>';
        }
    }

    // Tin báo: tóm tắt do báo cung cấp qua RSS; toàn văn đọc ở trang báo gốc (nút "Mở bài gốc").
    async function openExternal(id) {
        var box = el('news-article');
        state.reading = true;
        box.innerHTML = skeletonReader();
        box.hidden = false;
        try {
            var a = await Api.get('/api/news/external/' + encodeURIComponent(id));
            var src = Ui.safeUrl(a.url);
            var paras = (a.description || '').split(/(?<=[.!?…])\s+(?=[A-ZĐÂĂÊÔƠƯÁÀẢÃẠ0-9"“])/).reduce(function (acc, s) {
                // gộp câu thành đoạn ~3 câu cho dễ đọc
                if (!acc.length || acc[acc.length - 1].split(/[.!?…]\s/).length >= 3) acc.push(s); else acc[acc.length - 1] += ' ' + s;
                return acc;
            }, []);
            var srcHost = '';
            try { srcHost = src ? new URL(src).hostname.replace(/^www\./, '') : ''; } catch (e) { srcHost = ''; }
            var lead = paras.length > 1 ? paras.shift() : '';
            var body = paras.length ? paras.map(function (p) { return '<p>' + esc(p) + '</p>'; }).join('') : (lead ? '' : '<p>Báo chưa cung cấp đoạn tóm tắt cho tin này.</p>');
            var related = (a.related || []).slice(0, 3);
            // tin trước/sau: trong danh sách tin mới của CÙNG nguồn báo (mã tin dạng "<nguồn>-<mã>")
            var srcKey = String(id).split('-')[0], sequence = null;
            try {
                var list = await Api.get('/api/news?source=' + encodeURIComponent(srcKey) + '&page=1&pageSize=30');
                sequence = (list.items || []).filter(function (n) { return n.readerUrl; });
            } catch (e) { sequence = null; }
            showReader(box, { title: a.title, sourceName: a.sourceName, author: null, publishedAt: a.publishedAt, gameCode: a.gameCode,
                imageUrl: a.imageUrl, bodyHtml: body, lead: lead, minutes: readMinutes(a.description), srcUrl: src, srcHost: srcHost,
                selfUrl: '/news/index.html?ext=' + id, related: related, sequence: sequence });
        } catch (err) {
            box.innerHTML = '<div class="empty"><h3>Không mở được tin</h3><p>' + esc(err.message || '') + '</p><a class="btn btn-ghost" href="/news/index.html">← Tất cả tin</a></div>';
        }
    }

    document.addEventListener('DOMContentLoaded', function () {
        var params = new URLSearchParams(location.search);
        var g = (params.get('game') || '').toUpperCase();
        if (/^[A-Z]{2,8}$/.test(g)) state.game = g;
        el('news-from').max = el('news-to').max = ymd(new Date());

        var id = Ui.qsInt('id');
        var ext = params.get('ext');
        if (!(ext && /^[a-z]+-[0-9a-f]{16}$/.test(ext))) ext = null;
        if (id || ext) {
            // Trang đọc riêng: không dựng bộ lọc/danh sách. Lấy 30 tin mới nhất để có tên game, tin trước/sau, tin liên quan.
            document.querySelector('main').classList.add('news-reading');
            el('news-article').innerHTML = skeletonReader();
            el('news-article').hidden = false;
            Api.get('/api/news?page=1&pageSize=30').catch(function () { return {}; }).then(function (res) {
                games = res.games || [];
                latestNews = (res.items || []).filter(function (n) { return n.readerUrl; });
                if (id) openArticle(id); else openExternal(ext);
            });
            return;
        }

        el('news-games').addEventListener('click', function (e) {
            var b = e.target.closest('[data-game]');
            if (!b) return;
            state.game = b.dataset.game;
            reload();
        });
        el('news-source').addEventListener('change', function () { state.source = this.value; reload(); });
        document.querySelectorAll('[data-range]').forEach(function (b) {
            b.addEventListener('click', function () {
                setRange(b.dataset.range);
                if (b.dataset.range === 'custom') { el('news-from').focus(); if (!state.from && !state.to) return; }
                reload();
            });
        });
        el('news-from').addEventListener('change', onCustomDate);
        el('news-to').addEventListener('change', onCustomDate);
        var timer;
        el('news-search').addEventListener('input', function () {
            clearTimeout(timer);
            timer = setTimeout(function () { state.q = el('news-search').value.trim(); reload(); }, 350);
        });
        el('news-reset').addEventListener('click', function () {
            state.source = 'all'; state.q = ''; el('news-search').value = ''; el('news-from').value = ''; el('news-to').value = '';
            setRange('all'); reload();
        });
        el('news-pager').addEventListener('click', function (e) {
            var b = e.target.closest('[data-page]');
            if (!b || b.disabled) return;
            state.page = parseInt(b.dataset.page, 10);
            load();
            el('news-list-title').scrollIntoView({ behavior: 'smooth', block: 'start' });
        });
        syncUrl();
        load();
        loadSide();
        if (window.EtomsLive) EtomsLive.watch(['contentitem:*'], function () { load(true); loadSide(); }, { min: 10000 });   // Thời gian thực (04/12): dữ liệu đổi ở nơi khác thì tự vẽ lại, không phải tải lại trang.
    });
})();
