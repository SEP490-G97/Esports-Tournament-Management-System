(function () {
    function renderTicker(events) {
        var root = document.getElementById('ticker-root');
        if (!events || !events.length) { root.innerHTML = ''; return; }
        var innerRepeat = Math.max(1, Math.ceil(8.0 / events.length));
        var items = '';
        // Mỗi mục là một liên kết: "ĐĂNG KÝ" -> trang đăng ký của đúng giải đó, còn lại -> trang giải.
        // Chỉ bản đầu nhận focus bàn phím; các bản lặp (để chạy vòng) ẩn với trình đọc màn hình.
        for (var half = 0; half < 2; half++) {
            for (var rep = 0; rep < innerRepeat; rep++) {
                events.forEach(function (e) {
                    var first = half === 0 && rep === 0;
                    var url = Ui.safeUrl(e.url);
                    var inner = '<b class="ticker-label ticker-' + Ui.escapeHtml((e.kind || '').toLowerCase()) + '">' + Ui.escapeHtml(e.label) + '</b> ' + Ui.escapeHtml(e.text);
                    items += (url
                        ? '<a class="ticker-item" href="' + Ui.escapeHtml(url) + '" data-kind="' + Ui.escapeHtml(e.kind || '') + '"' + (first ? '' : ' tabindex="-1" aria-hidden="true"') + '>' + inner + '</a>'
                        : '<span class="ticker-item"' + (first ? '' : ' aria-hidden="true"') + '>' + inner + '</span>') +
                        '<span class="ticker-dot" aria-hidden="true">◆</span>';
                });
            }
        }
        root.innerHTML =
            '<section class="fullbleed ticker-bar"><div class="wrap ticker-wrap">' +
            '<span class="ticker-tag">SỰ KIỆN</span>' +
            '<div class="ticker-view"><div class="ticker-track">' + items + '</div></div>' +
            '</div></section>';
        // Ban tổ chức / Admin không đăng ký thi đấu: bấm "ĐĂNG KÝ" thì mở trang giải thay vì trang đăng ký.
        root.querySelectorAll('a.ticker-item[data-kind="REGISTER"]').forEach(function (a) {
            a.addEventListener('click', function (ev) {
                var role = document.documentElement.getAttribute('data-role');
                if (role === 'ORGANIZER' || role === 'ADMIN') {
                    var m = /tournamentId=(\d+)/.exec(a.getAttribute('href') || '');
                    if (m) { ev.preventDefault(); location.href = '/bracket/view.html?id=' + m[1]; }
                }
            });
        });
    }

    function setStat(id, value) {
        var el = document.getElementById(id);
        if (!el) return;
        el.classList.remove('stat-loading');
        el.setAttribute('data-count', String(value || 0));
        el.textContent = '0';
    }

    function animateCounters() {
        function animateCount(el) {
            var target = parseInt(el.getAttribute('data-count'), 10) || 0;
            if (target === 0) { el.textContent = '0'; return; }
            var start = performance.now(), dur = 1100;
            function tick(now) {
                var p = Math.min((now - start) / dur, 1);
                el.textContent = Math.round(target * (1 - Math.pow(1 - p, 3))).toLocaleString('vi-VN');
                if (p < 1) requestAnimationFrame(tick);
            }
            requestAnimationFrame(tick);
        }
        var counters = document.querySelectorAll('[data-count]');
        if ('IntersectionObserver' in window) {
            var co = new IntersectionObserver(function (es) {
                es.forEach(function (e) { if (e.isIntersecting) { animateCount(e.target); co.unobserve(e.target); } });
            }, { threshold: 0.5 });
            counters.forEach(function (el) { co.observe(el); });
        } else { counters.forEach(animateCount); }
    }

    function wireReveal() {
        var revealTargets = document.querySelectorAll('.home-section, .ad-band .wrap, .feat-card, .team-card, .game-chip, .step');
        revealTargets.forEach(function (el, i) { el.classList.add('reveal'); el.style.transitionDelay = ((i % 6) * 60) + 'ms'; });
        if ('IntersectionObserver' in window) {
            var io = new IntersectionObserver(function (es) {
                es.forEach(function (e) { if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); } });
            }, { threshold: 0.12 });
            revealTargets.forEach(function (el) { io.observe(el); });
        } else { revealTargets.forEach(function (el) { el.classList.add('in'); }); }
    }

    // Khung đầu trang: ảnh nền chạy luân phiên 6 giây/ảnh, rồng 3D bay phía trên. Có banner sự kiện / quà tặng đang chạy
    // (Admin đăng ở /admin/ads.html) thì ảnh banner thay cho 3 ảnh nền mặc định. Không có thẻ chú thích đè lên nội dung
    // (góp ý 28/11: che trang chủ; tin bài đã có ở trang Tin tức) — tên banner chỉ hiện khi rê chuột vào chấm chuyển ảnh.
    var heroState = { root: null, slides: [], dots: [], current: 0, timer: null };

    function heroLoadLazy() {
        heroState.slides.forEach(function (s) { if (s.dataset.bg) { s.style.backgroundImage = 'url("' + s.dataset.bg.replace(/"/g, '%22') + '")'; delete s.dataset.bg; } });
    }
    function heroShow(i) {
        var n = heroState.slides.length;
        if (!n) return;
        heroLoadLazy();
        heroState.current = (i + n) % n;
        heroState.slides.forEach(function (s, idx) { s.classList.toggle('active', idx === heroState.current); });
        heroState.dots.forEach(function (d, idx) { d.classList.toggle('active', idx === heroState.current); d.setAttribute('aria-current', idx === heroState.current ? 'true' : 'false'); });
    }
    function heroStop() { if (heroState.timer) { clearInterval(heroState.timer); heroState.timer = null; } }
    function heroStart() {
        heroStop();
        if (heroState.slides.length > 1) heroState.timer = setInterval(function () { heroShow(heroState.current + 1); }, 6000);
    }
    function heroBind() {
        var root = heroState.root;
        heroState.slides = Array.prototype.slice.call(root.querySelectorAll('.hero-slide'));
        heroState.dots = Array.prototype.slice.call(root.querySelectorAll('.hero-dots button'));
        heroState.dots.forEach(function (d) { d.addEventListener('click', function () { heroShow(parseInt(d.dataset.slide, 10)); heroStart(); }); });
        heroShow(0);
        heroStart();
    }

    function wireHeroCarousel() {
        heroState.root = document.getElementById('heroCarousel');
        if (!heroState.root) return;
        // Ảnh nền sau ảnh đầu chỉ tải khi trang đã hiện xong (trước đây cả 3 ảnh nặng tải cùng lúc khi mở trang).
        if (document.readyState === 'complete') setTimeout(heroLoadLazy, 1500); else window.addEventListener('load', function () { setTimeout(heroLoadLazy, 1500); });
        heroState.root.addEventListener('mouseenter', heroStop);
        heroState.root.addEventListener('mouseleave', heroStart);
        heroBind();
    }

    // Banner đang chạy (tối đa 6) thành các ảnh của khung đầu. Lỗi hoặc không có banner thì giữ ảnh nền mặc định.
    async function loadHeroBanners() {
        if (!heroState.root) return;
        var list;
        try { list = await Api.get('/api/home/banners'); } catch (e) { return; }
        list = (list || []).filter(function (b) { return Ui.safeUrl(b.imageUrl); }).slice(0, 6);
        if (!list.length) return;
        var root = heroState.root;
        heroStop();
        root.querySelectorAll('.hero-slide').forEach(function (s) { s.remove(); });
        var scrim = root.querySelector('.hero-scrim');
        list.forEach(function (b, idx) {
            var s = document.createElement('div');
            s.className = 'hero-slide is-banner';
            s.dataset.bg = Ui.safeUrl(b.imageUrl);
            root.insertBefore(s, scrim);
            if (idx === 0) { s.style.backgroundImage = 'url("' + s.dataset.bg.replace(/"/g, '%22') + '")'; delete s.dataset.bg; }
        });
        var dots = root.querySelector('.hero-dots');
        dots.innerHTML = list.map(function (b, idx) {
            return '<button type="button" data-slide="' + idx + '" aria-label="' + Ui.escapeHtml(b.title) + '" title="' + Ui.escapeHtml(b.title) + '"></button>';
        }).join('');
        dots.hidden = list.length < 2;
        heroBind();
    }

    // Thẻ giải ở trang chủ KHÔNG có nút "Đăng ký cho đội" (góp ý nhóm 18/11): bấm thẻ để vào trang giải,
    // đăng ký ở đó (nút đăng ký nằm trên trang giải).
    // Một hàng 4 giải, bấm ‹ › hai bên để trượt (vuốt được trên điện thoại).
    function renderFeatured(list) {
        var root = document.getElementById('featured-list');
        if (!list || !list.length) {
            root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Chưa có giải đấu nào</h3><p>Các giải đã công bố sẽ hiển thị tại đây.</p></div></div>';
            return;
        }
        var html = '<div class="feat-carousel"><button type="button" class="feat-nav prev" aria-label="Giải trước">‹</button>' +
            '<div class="feat-track" tabindex="0" aria-label="Giải đấu nổi bật">';
        list.forEach(function (t) {
            var pct = t.maxTeams === 0 ? 0 : Math.floor(t.teams * 100 / t.maxTeams);
            html +=
                '<div class="feat-slide d-flex flex-column">' +
                '<a class="feat-card d-block flex-grow-1" href="/bracket/view.html?id=' + t.tournamentId + '" style="color:inherit">' +
                '<div class="feat-cover" style="background-image:linear-gradient(180deg, rgba(10,14,23,.2), rgba(10,14,23,.8)), url(\'' + Ui.escapeHtml(t.imageUrl) + '\')">' +
                '<span class="badge ' + Ui.escapeHtml(t.statusClass) + '">' + Ui.escapeHtml(t.status) + '</span>' +
                '<span class="feat-game">' + Ui.escapeHtml(t.game) + '</span></div>' +
                '<div class="feat-body">' +
                '<div class="feat-name">' + Ui.escapeHtml(t.name) + '</div>' +
                '<div class="feat-meta">' +
                '<div><span class="k">Giải thưởng</span><span class="v accent">' + Ui.escapeHtml(t.prize) + '</span></div>' +
                '<div><span class="k">Số đội</span><span class="v">' + t.teams + '/' + t.maxTeams + '</span></div>' +
                '</div>' +
                '<div class="feat-bar"><span style="width:' + pct + '%"></span></div>' +
                '</div></a>' +
                '</div>';
        });
        html += '</div><button type="button" class="feat-nav next" aria-label="Giải sau">›</button></div>';
        root.innerHTML = html;

        var track = root.querySelector('.feat-track');
        var prev = root.querySelector('.feat-nav.prev'), next = root.querySelector('.feat-nav.next');
        function sync() {
            prev.disabled = track.scrollLeft <= 2;
            next.disabled = track.scrollLeft + track.clientWidth >= track.scrollWidth - 2;
        }
        prev.addEventListener('click', function () { track.scrollBy({ left: -track.clientWidth, behavior: 'smooth' }); });
        next.addEventListener('click', function () { track.scrollBy({ left: track.clientWidth, behavior: 'smooth' }); });
        track.addEventListener('scroll', sync, { passive: true });
        window.addEventListener('resize', sync);
        sync();
    }

    function renderTeams(list) {
        var root = document.getElementById('teams-list');
        if (!list || !list.length) {
            root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Chưa có đội nào</h3><p>Hãy là đội đầu tiên trên hệ thống.</p><a class="btn btn-primary" data-hide-roles="ORGANIZER ADMIN" href="/team/create.html">Tạo đội mới</a></div></div>';
            return;
        }
        // Ô đội dạng thẻ dọc: logo, tên, tựa game, sĩ số theo luật game và số trận thắng.
        var html = '<div class="row g-3">';
        list.forEach(function (t) {
            var logo = Ui.safeUrl(t.logoUrl)
                ? '<img class="ht-logo" src="' + Ui.escapeHtml(Ui.safeUrl(t.logoUrl)) + '" alt="" loading="lazy" />'
                : '<span class="ht-logo ht-logo-text">' + Ui.escapeHtml(t.tag && t.tag.length > 0 ? t.tag.substring(0, 2) : '?') + '</span>';
            html +=
                '<div class="col-6 col-md-4 col-xl-2">' +
                '<a class="home-team h-100" href="/team/details.html?id=' + Number(t.teamId) + '" aria-label="Hồ sơ đội ' + Ui.escapeHtml(t.name) + '">' +
                logo +
                '<div class="ht-name" title="' + Ui.escapeHtml(t.name) + '">' + Ui.escapeHtml(t.name) + '</div>' +
                '<div class="ht-tag">[' + Ui.escapeHtml(t.tag) + ']</div>' +
                '<span class="ht-game">' + Ui.escapeHtml(t.gameTitle) + '</span>' +
                '<div class="ht-stats">' +
                '<div><strong>' + Number(t.memberCount) + '<small>/' + Number(t.maxRoster) + '</small></strong><span>thành viên</span></div>' +
                '<div><strong>' + Number(t.wins) + '</strong><span>trận thắng</span></div>' +
                '</div>' +
                '<div class="ht-captain" title="Đội trưởng">★ ' + Ui.escapeHtml(t.captainName) + '</div>' +
                '</a></div>';
        });
        html += '</div>';
        root.innerHTML = html;
    }

    function renderGames(list) {
        var root = document.getElementById('games-list');
        var html = '';
        (list || []).forEach(function (g) {
            var icon = g.logoUrl
                ? '<img src="' + Ui.escapeHtml(g.logoUrl) + '" alt="' + Ui.escapeHtml(g.title) + '" />'
                : '<span class="game-ico">' + Ui.escapeHtml(g.shortCode && g.shortCode.length > 0 ? g.shortCode.substring(0, 1) : '?') + '</span>';
            // Bấm vào game -> danh sách giải lọc đúng game đó.
            var n = Number(g.tournamentCount) || 0;
            var body = icon + '<div class="minw-0"><div class="gt">' + Ui.escapeHtml(g.title) + '</div><div class="gc">' + (n ? n + ' giải' : 'Chưa có giải') + '</div></div>';
            html += '<div class="col-6 col-sm-4 col-lg-2"><a class="game-chip game-chip-link h-100" href="/tournament/index.html?gameId=' + Number(g.gameId) + '"' +
                ' aria-label="Xem các giải ' + Ui.escapeHtml(g.title) + '">' + body + '</a></div>';
        });
        root.innerHTML = html;
    }

    function pad2(n) { return String(n).padStart(2, '0'); }
    function fmtDate(iso) {
        var d = Ui.parseUtc(iso);
        return pad2(d.getDate()) + '/' + pad2(d.getMonth() + 1) + '/' + d.getFullYear();
    }

    var NEWS_IMAGES = ['/images/news/news-1.jpg', '/images/news/news-2.jpg', '/images/news/news-3.jpg'];

    // UC-46 — kênh đang phát trực tiếp; bấm vào mở đúng kênh đó ở tab "Trực tiếp" của giải.
    function renderLive(list) {
        var band = document.getElementById('live-band');
        var row = document.getElementById('live-row');
        if (!band || !row) return;
        if (!list || !list.length) { band.hidden = true; return; }
        var esc = Ui.escapeHtml;
        row.innerHTML = list.map(function (l) {
            return '<div class="col-12 col-md-6 col-xl-3"><a class="live-card h-100" href="/tournament/live.html?id=' + Number(l.tournamentId) +
                '&stream=' + Number(l.livestreamId) + '">' +
                '<span class="badge badge-live"><span class="live-dot"></span>Đang phát</span>' +
                '<span class="live-card-title">' + esc(l.title) + '</span>' +
                '<span class="live-card-sub">' + esc(l.tournamentName) + ' · ' + esc(l.platformLabel) + '</span>' +
                '<span class="live-card-go">Xem ngay →</span></a></div>';
        }).join('');
        band.hidden = false;
    }

    // UC-42 — nhà tài trợ thật của các giải đang công khai. Ô đầu (hạng cao nhất) to, các ô sau nhỏ.
    // Bấm được: website nhà tài trợ (tab mới) và trang giải được tài trợ.
    function renderSponsors(list) {
        var band = document.getElementById('sponsor-band');
        var row = document.getElementById('sponsor-row');
        if (!band || !row) return;
        if (!list || !list.length) { band.hidden = true; return; }
        var esc = Ui.escapeHtml;
        function logo(s, cls) {
            var src = Ui.safeUrl(s.logoUrl);
            return src
                ? '<img class="' + cls + '" src="' + esc(src) + '" alt="Logo ' + esc(s.name) + '" loading="lazy" />'
                : '<span class="' + cls + ' sponsor-initial">' + esc((s.name || '?').trim().charAt(0).toUpperCase()) + '</span>';
        }
        var main = list[0];
        var mainSite = Ui.safeUrl(main.websiteUrl);
        var html = '<div class="col-12' + (list.length > 1 ? ' col-lg-6' : '') + '"><div class="ad-slot ad-main h-100">' +
            '<div class="min-w-0"><div class="ad-kicker">Nhà tài trợ hạng ' + esc(main.tierLabel) + '</div>' +
            '<div class="ad-title">' + esc(main.name) + '</div>' +
            '<div class="ad-sub">Đồng hành cùng ' + esc(main.tournamentName) + '.</div>' +
            '<div class="btn-row mt-3 mb-0">' +
            (mainSite ? '<a class="btn btn-primary btn-sm" href="' + esc(mainSite) + '" target="_blank" rel="noopener noreferrer sponsored">Website nhà tài trợ ↗</a>' : '') +
            '<button type="button" class="btn btn-ghost btn-sm sponsor-ghost" data-sponsor="' + esc(main.name) + '">Xem chi tiết</button>' +
            '<a class="btn btn-ghost btn-sm sponsor-ghost" href="/bracket/view.html?id=' + Number(main.tournamentId) + '">Xem giải</a></div></div>' +
            '<span data-sponsor="' + esc(main.name) + '" title="Xem chi tiết nhà tài trợ">' + logo(main, 'sponsor-logo-lg') + '</span></div></div>';
        // Ô nhỏ: bấm mở hộp chi tiết nhà tài trợ (website + các giải được tài trợ).
        list.slice(1).forEach(function (s) {
            html += '<div class="col-6 col-lg-3"><a class="ad-slot sponsor-card h-100" href="/bracket/view.html?id=' + Number(s.tournamentId) +
                '" data-sponsor="' + esc(s.name) + '" title="Xem chi tiết nhà tài trợ">' +
                logo(s, 'sponsor-logo') +
                '<span class="sponsor-name">' + esc(s.name) + '</span>' +
                '<span class="badge badge-gold">Hạng ' + esc(s.tierLabel) + '</span>' +
                '<span class="sponsor-tour">' + esc(s.tournamentName) + '</span>' +
                '<span class="sponsor-more">Xem chi tiết →</span></a></div>';
        });
        row.innerHTML = html;
        band.hidden = false;
    }

    // Tin mới nhất (ETOMS + báo, /api/news). Bấm tin nào cũng mở trang đọc tin của ETOMS.
    function renderNews(list) {
        var root = document.getElementById('news-root');
        if (!list || !list.length) {
            root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Chưa có tin tức nào</h3></div></div>';
            return;
        }
        var esc = Ui.escapeHtml;
        function href(n) { return n.readerUrl; }   // đọc ngay trên ETOMS (tin báo có nút đọc toàn bài)
        function target() { return ''; }
        function cover(n, i) {
            var img = Ui.safeUrl(n.imageUrl) || NEWS_IMAGES[i % NEWS_IMAGES.length];
            return esc(img).replace(/'/g, '%27');
        }
        var lead = list[0];
        var rest = list.slice(1, 5);

        var leadHtml =
            '<a class="news-lead" href="' + esc(href(lead) || '/news/index.html') + '"' + target(lead) + ' style="color:inherit">' +
            '<div class="news-cover" style="background-image:linear-gradient(180deg, rgba(10,14,23,.15), rgba(10,14,23,.75)), url(\'' + cover(lead, 0) + '\')"><span class="news-cat">' + esc(lead.sourceName) + '</span></div>' +
            '<div class="news-lead-body">' +
            (lead.publishedAt ? '<div class="news-meta">' + fmtDate(lead.publishedAt) + '</div>' : '') +
            '<h3>' + esc(lead.title) + '</h3>' +
            (lead.summary ? '<p>' + esc(lead.summary) + '</p>' : '') +
            '</div></a>';

        var listHtml = '<div class="news-list">';
        rest.forEach(function (n, i) {
            listHtml +=
                '<a class="news-item" href="' + esc(href(n) || '/news/index.html') + '"' + target(n) + ' style="color:inherit">' +
                '<span class="news-thumb" style="background-image:url(\'' + cover(n, i + 1) + '\');background-size:cover;background-position:center;color:transparent"></span>' +
                '<div><div class="news-cat-sm">' + esc(n.sourceName) + '</div><h4>' + esc(n.title) + '</h4></div></a>';
        });
        listHtml += '<a class="btn btn-ghost btn-sm mt-2" href="/news/index.html">Xem tất cả tin tức →</a></div>';

        root.innerHTML = '<div class="news-grid">' + leadHtml + listHtml + '</div>';
    }

    async function loadNews() {
        try {
            var res = await Api.get('/api/news?pageSize=5');
            renderNews(res.items || []);
        } catch (e) { renderNews([]); }
    }

    // Làm mới ngầm (thời gian thực 04/12): giải mới, livestream bắt đầu phát, nhà tài trợ, tin tức... đổi ở nơi khác
    // thì trang chủ tự cập nhật — số liệu đổi thẳng (không chạy lại hiệu ứng đếm), lỗi thoáng qua thì giữ nội dung.
    async function refreshSummary() {
        var summary;
        try { summary = await Api.get('/api/home/summary'); } catch (e) { return; }
        renderTicker(summary.events);
        [['stat-tournaments', summary.stats.tournaments], ['stat-teams', summary.stats.teams],
            ['stat-players', summary.stats.players], ['stat-games', summary.stats.games]].forEach(function (s) {
            var el = document.getElementById(s[0]);
            if (!el) return;
            el.setAttribute('data-count', String(s[1] || 0));
            el.textContent = (s[1] || 0).toLocaleString('vi-VN');
        });
        renderFeatured(summary.featured);
        renderTeams(summary.teams);
        renderGames(summary.games);
        renderSponsors(summary.sponsors);
        renderLive(summary.liveNow);
        loadNews();
    }

    document.addEventListener('DOMContentLoaded', async function () {
        wireHeroCarousel();
        loadHeroBanners();   // không chờ: banner chậm cũng không giữ trang chủ
        try {
            var summary = await Api.get('/api/home/summary');
            renderTicker(summary.events);
            setStat('stat-tournaments', summary.stats.tournaments);
            setStat('stat-teams', summary.stats.teams);
            setStat('stat-players', summary.stats.players);
            setStat('stat-games', summary.stats.games);

            renderFeatured(summary.featured);
            renderTeams(summary.teams);
            renderGames(summary.games);
            loadNews();   // không chờ: tin báo lấy từ nguồn ngoài, chậm cũng không giữ trang chủ
            renderSponsors(summary.sponsors);
            renderLive(summary.liveNow);
        } catch (e) {
            renderFeatured([]);
            renderTeams([]);
            renderGames([]);
            loadNews();
        }
        wireReveal();
        animateCounters();
        if (window.EtomsLive) EtomsLive.watch(null, refreshSummary, { min: 8000 });   // chủ đề theo trang: layout.js LIST_TOPICS['/']
    });
})();
