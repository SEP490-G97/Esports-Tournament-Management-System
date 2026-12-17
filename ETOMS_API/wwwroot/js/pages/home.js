(function () {
    function renderTicker(events) {
        var root = document.getElementById('ticker-root');
        root.hidden = !events || !events.length;   // không có sự kiện: bỏ luôn chỗ giữ sẵn (CSS) của dải chữ chạy
        if (root.hidden) { root.innerHTML = ''; return; }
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

    // Khung đầu trang: các nền đấu trường (ảnh nằm trong CSS: .hs-1..10, có bản riêng cho điện thoại) chuyển mờ dần 8 giây/nền.
    // 17/12: banner Admin không còn làm nền (ảnh chụp sự kiện có khán giả, chữ làm rối khung đầu) — banner đang chạy hiện trong dải
    // "Sự kiện" ngay trên khung đầu, bấm vào mở trang sự kiện có ảnh đầy đủ.
    var heroState = { root: null, slides: [], dots: [], current: 0, timer: null, req: 0 };

    // Tải + giải mã xong ảnh rồi mới đổi: ảnh không "bật" ra giữa lúc chuyển cảnh. Lớp .on mới gắn ảnh nền, nên nền 2, 3 chỉ tải khi sắp dùng.
    function heroReady(s) {
        s.classList.add('on');
        var m = /url\("?([^")]+)"?\)/.exec(getComputedStyle(s).backgroundImage);
        if (!m) return Promise.resolve();
        var im = new Image();
        im.src = m[1];
        return (im.decode ? im.decode() : new Promise(function (ok) { im.onload = im.onerror = ok; })).catch(function () { });
    }
    function heroShow(i) {
        var n = heroState.slides.length;
        if (!n) return;
        var next = (i + n) % n, req = ++heroState.req;
        if (next === heroState.current) return;
        heroReady(heroState.slides[next]).then(function () {
            if (req !== heroState.req) return;   // đã chọn ảnh khác trong lúc chờ tải
            var prev = heroState.current;
            heroState.current = next;
            // Ảnh cũ giữ nguyên bên dưới, ảnh mới hiện dần lên trên → không có lúc nào bị tối / chớp.
            heroState.slides.forEach(function (s, idx) { s.classList.toggle('prev', idx === prev); s.classList.toggle('active', idx === next); });
            heroState.root.classList.toggle('own-trophy', heroState.slides[next].hasAttribute('data-own-trophy'));
            heroState.dots.forEach(function (d, idx) { d.classList.toggle('active', idx === next); d.setAttribute('aria-current', idx === next ? 'true' : 'false'); });
            if (n > 1) heroReady(heroState.slides[(next + 1) % n]);
        });
    }
    function heroStop() { if (heroState.timer) { clearInterval(heroState.timer); heroState.timer = null; } }
    function heroStart() {
        heroStop();
        if (heroState.slides.length > 1 && !reduceMotion) heroState.timer = setInterval(function () { if (!document.hidden) heroShow(heroState.current + 1); }, 8000);
    }

    function wireHeroCarousel() {
        heroState.root = document.getElementById('heroCarousel');
        if (!heroState.root) return;
        heroState.slides = Array.prototype.slice.call(heroState.root.querySelectorAll('.hero-slide'));
        heroState.dots = Array.prototype.slice.call(heroState.root.querySelectorAll('.hero-dots button'));
        heroState.dots.forEach(function (d) { d.addEventListener('click', function () { heroShow(parseInt(d.dataset.slide, 10)); heroStart(); }); });
        heroState.root.addEventListener('mouseenter', heroStop);
        heroState.root.addEventListener('mouseleave', heroStart);
        // Nền kế tiếp tải sau khi trang đã hiện xong
        var warm = function () { setTimeout(function () { if (heroState.slides[1]) heroReady(heroState.slides[1]); }, 1500); };
        if (document.readyState === 'complete') warm(); else window.addEventListener('load', warm);
        heroStart();
    }

    // Banner sự kiện / quà tặng đang chạy (Admin đăng ở /admin/ads.html): đứng đầu dải "Sự kiện".
    var tickerBanners = [], tickerEvents = null;
    function showTicker(events) { tickerEvents = events || []; renderTicker(tickerBanners.concat(tickerEvents)); }
    async function loadBanners() {
        var list;
        try { list = await Api.get('/api/home/banners'); } catch (e) { return; }
        tickerBanners = (list || []).slice(0, 6).map(function (b) {
            return { kind: 'EVENT', label: b.bannerType === 'GIVEAWAY' ? 'QUÀ TẶNG' : 'NỔI BẬT', text: b.title, url: '/events/index.html?id=' + Number(b.systemBannerId) };
        });
        if (tickerEvents) showTicker(tickerEvents);
    }

    // Thẻ giải ở trang chủ KHÔNG có nút "Đăng ký cho đội" (góp ý nhóm 18/11): bấm thẻ để vào trang giải,
    // đăng ký ở đó (nút đăng ký nằm trên trang giải).
    // Một hàng 4 giải, bấm ‹ › hai bên để trượt (vuốt được trên điện thoại).
    function renderFeatured(list, games) {
        var logos = {};
        (games || []).forEach(function (g) { if (g.logoUrl) logos[g.title] = Ui.safeUrl(g.logoUrl); });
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
                '<a class="feat-card flex-grow-1" href="/bracket/view.html?id=' + t.tournamentId + '" style="color:inherit">' +
                (/tournament-cover\.svg$/.test(t.imageUrl || '') || !Ui.safeUrl(t.imageUrl)
                    ? '<div class="feat-cover feat-cover-game">' + (logos[t.game] ? '<img class="feat-cover-logo" src="' + Ui.escapeHtml(logos[t.game]) + '" alt="" loading="lazy">' : '')
                    : '<div class="feat-cover" style="background-image:linear-gradient(180deg, rgba(10,14,23,.2), rgba(10,14,23,.8)), url(\'' + Ui.escapeHtml(t.imageUrl) + '\')">') +
                '<span class="badge ' + Ui.escapeHtml(t.statusClass) + '">' + Ui.escapeHtml(t.status) + '</span>' +
                '<span class="feat-game">' + Ui.escapeHtml(t.game) + '</span></div>' +
                '<div class="feat-body">' +
                '<div class="feat-name">' + Ui.escapeHtml(t.name) + '</div>' +
                '<div class="feat-meta">' +
                '<div><span class="k">Giải thưởng</span><span class="v accent" title="' + Ui.escapeHtml(t.prize || '') + '">' + Ui.escapeHtml(t.prize || 'Chưa công bố') + '</span></div>' +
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
        // Lưới tự co giãn theo bề rộng cột giữa (không cố định 6 cột như khi trang còn một cột).
        var html = '<div class="ht-grid">';
        list.forEach(function (t) {
            var logo = Ui.safeUrl(t.logoUrl)
                ? '<img class="ht-logo" src="' + Ui.escapeHtml(Ui.safeUrl(t.logoUrl)) + '" alt="" loading="lazy" />'
                : '<span class="ht-logo ht-logo-text">' + Ui.escapeHtml(t.tag && t.tag.length > 0 ? t.tag.substring(0, 2) : '?') + '</span>';
            html +=
                '<div>' +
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

    // Cột trái: bộ môn xếp theo số giải (nhiều giải lên trước), game chưa có giải ẩn bớt sau nút "Xem thêm".
    function renderGames(list) {
        var root = document.getElementById('games-list');
        var esc = Ui.escapeHtml;
        // logo theo tên game: thẻ giải ở "Đang diễn ra"/"Sắp diễn ra" dùng khi giải chưa có ảnh bìa riêng
        var known = Object.keys(gameLogos).length;
        (list || []).forEach(function (g) { var u = Ui.safeUrl(g.logoUrl); if (u) gameLogos[g.title] = u; });
        if (!known && Object.keys(gameLogos).length) {
            renderTourSections();
            // thẻ giải nổi bật ở hero đang dùng logo ETOMS dự phòng vì logo game chưa về: vẽ lại (giữ nguyên giải đang xem)
            var fb = document.querySelector("#hero-spot .hx-spot-cover.is-fallback");
            if (fb && spotList.length) showSpot(false);   // không chạy lại hiệu ứng
        }
        list = (list || []).slice().sort(function (a, b) { return (Number(b.tournamentCount) || 0) - (Number(a.tournamentCount) || 0); });
        if (!list.length) { root.innerHTML = emptyHtml('ti-device-gamepad-2', 'Chưa có tựa game nào.'); return; }
        var max = Math.max.apply(null, list.map(function (g) { return Number(g.tournamentCount) || 0; }).concat([1]));
        root.innerHTML = '<div class="ha-list" id="games-ul">' + list.map(function (g) {
            var icon = g.logoUrl
                ? '<img src="' + esc(g.logoUrl) + '" alt="" loading="lazy" />'
                : '<span class="game-ico">' + esc(g.shortCode && g.shortCode.length > 0 ? g.shortCode.substring(0, 1) : '?') + '</span>';
            // Bấm vào game -> danh sách giải lọc đúng game đó.
            var n = Number(g.tournamentCount) || 0;
            return '<a class="ha-game game-chip-link" href="/tournament/index.html?gameId=' + Number(g.gameId) + '" aria-label="Xem các giải ' + esc(g.title) + '">' +
                icon + '<span class="ha-game-t">' + esc(g.title) + '<span class="ha-game-bar"><span style="width:' + Math.round(n * 100 / max) + '%"></span></span></span>' +
                '<span class="ha-game-n">' + (n ? n.toLocaleString('vi-VN') : '—') + '</span></a>';
        }).join('') + '</div>';
        Ui.limitList(document.getElementById('games-ul'), 6);
    }

    // ---------- Khối phụ hai bên (dữ liệu thật từ API công khai, không có dữ liệu thì hiện trạng thái trống) ----------
    function emptyHtml(icon, text) {
        return '<div class="ha-empty"><i class="ti ' + icon + '" aria-hidden="true"></i><span>' + Ui.escapeHtml(text) + '</span></div>';
    }
    function fmtShort(iso) {
        var d = Ui.parseUtc(iso);
        if (!d || isNaN(d.getTime())) return '';
        return pad2(d.getHours()) + ':' + pad2(d.getMinutes()) + ' · ' + pad2(d.getDate()) + '/' + pad2(d.getMonth() + 1);
    }
    function money(v) { return Number(v) > 0 ? Number(v).toLocaleString('vi-VN') + ' đ' : 'Miễn phí'; }
    function dayMonth(iso) { var d = Ui.parseUtc(iso); return d && !isNaN(d.getTime()) ? pad2(d.getDate()) + '/' + pad2(d.getMonth() + 1) : ''; }

    // ---------- Cột giữa: "Đang diễn ra" và "Sắp diễn ra" (dữ liệu /api/tournaments) ----------
    var gameLogos = {}, tourLists = { ongoing: null, upcoming: null };
    function tourCard(t) {
        var esc = Ui.escapeHtml;
        var img = Ui.safeUrl(t.imageUrl);
        var useImg = img && !/tournament-cover\.svg$/.test(img);
        var logo = gameLogos[t.game];
        var cover = useImg
            ? '<span class="ht-tour-cover" style="background-image:url(\'' + esc(img).replace(/'/g, '%27') + '\')">'
            : '<span class="ht-tour-cover is-game">' + (logo ? '<img src="' + esc(logo) + '" alt="" loading="lazy">' : '<i class="ti ti-tournament" aria-hidden="true"></i>');
        var range = dayMonth(t.startAt) + (t.endAt && dayMonth(t.endAt) !== dayMonth(t.startAt) ? ' – ' + dayMonth(t.endAt) : '');
        return '<a class="ht-tour" href="/bracket/view.html?id=' + Number(t.tournamentId) + '">' + cover +
            '</span>' +
            '<span class="ht-tour-body">' +
            '<span class="ht-tour-top"><span class="ht-tour-game">' + esc(t.game || '') + '</span>' +
            '<span class="badge ' + esc(t.statusClass || 'badge-soft') + '">' + esc(t.statusLabel || '') + '</span></span>' +
            '<span class="ht-tour-name" title="' + esc(t.name) + '">' + esc(t.name) + '</span>' +
            '<span class="ht-tour-meta">' +
            (range ? '<span><i class="ti ti-calendar" aria-hidden="true"></i>' + esc(range) + '</span>' : '') +
            '<span><i class="ti ti-users" aria-hidden="true"></i>' + Number(t.teams) + '/' + Number(t.maxTeams) + ' đội</span>' +
            '<span><i class="ti ti-' + (t.isOnline ? 'world' : 'map-pin') + '" aria-hidden="true"></i>' + esc(t.isOnline ? 'Trực tuyến' : (t.region || 'Trực tiếp')) + '</span>' +
            '</span>' +
            '<span class="ht-tour-prize" title="' + esc(t.prize || '') + '"><i class="ti ti-trophy" aria-hidden="true"></i><span>' + esc(t.prize || 'Chưa công bố') + '</span></span>' +
            '</span></a>';
    }
    function renderTourSections() {
        [['ongoing', 'ongoing-list', 'ti-player-play', 'Hiện chưa có giải nào đang diễn ra.'],
         ['upcoming', 'upcoming-list', 'ti-calendar-time', 'Chưa có giải nào sắp khởi tranh.']].forEach(function (s) {
            var list = tourLists[s[0]], root = document.getElementById(s[1]);
            if (!root || list === null) return;
            root.innerHTML = list.length ? list.map(tourCard).join('') : emptyHtml(s[2], s[3]);
            root.classList.toggle('is-empty', !list.length);
        });
    }

    // Khung đầu: các giải SẮP KHỞI TRANH GẦN NHẤT (đã công bố, ngày khai mạc còn ở tương lai, gồm cả giải đang mở đăng ký),
    // tối đa 3 giải, xếp theo ngày khai mạc sớm nhất. Chấm dưới ảnh để chuyển giải; tự chuyển 8 giây/giải
    // (dừng khi rê chuột/đang chọn trong thẻ, khi tab ẩn, hoặc khi bật "giảm chuyển động").
    var cdTimer = null, spotList = [], spotIdx = 0, spotRotate = null, spotHold = false;
    var reduceMotion = !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);
    function renderSpotlight(list) {
        var box = document.getElementById('hero-spot');
        if (!box) return;
        var prevId = spotList[spotIdx] && spotList[spotIdx].tournamentId;
        spotList = (list || []).slice(0, 3);
        spotIdx = Math.max(0, spotList.findIndex(function (t) { return t.tournamentId === prevId; }));
        if (!spotList.length) {
            if (cdTimer) { clearInterval(cdTimer); cdTimer = null; }
            box.hidden = true; box.innerHTML = ''; document.getElementById('heroCarousel').classList.remove('has-spot'); return;
        }
        if (!box.dataset.wired) {
            box.dataset.wired = '1';
            box.addEventListener('click', function (e) {
                var b = e.target.closest('[data-spot]');
                if (!b) return;
                spotIdx = Number(b.dataset.spot) || 0;
                showSpot(false, false);
            });
            ['mouseenter', 'focusin'].forEach(function (ev) { box.addEventListener(ev, function () { spotHold = true; }); });
            ['mouseleave', 'focusout'].forEach(function (ev) { box.addEventListener(ev, function () { spotHold = false; }); });
        }
        showSpot(box.hidden || box.classList.contains('is-loading'));
        box.classList.remove('is-loading'); box.removeAttribute('aria-busy');
        if (spotRotate) { clearInterval(spotRotate); spotRotate = null; }
        if (spotList.length > 1 && !reduceMotion) spotRotate = setInterval(function () {
            if (spotHold || document.hidden) return;
            spotIdx = (spotIdx + 1) % spotList.length;
            showSpot(false, true);
        }, 8000);
    }
    function showSpot(firstShow, auto) {
        var box = document.getElementById('hero-spot');
        var t = spotList[spotIdx];
        if (!box || !t) return;
        if (cdTimer) { clearInterval(cdTimer); cdTimer = null; }
        var esc = Ui.escapeHtml;
        var img = Ui.safeUrl(t.imageUrl);
        // 12/12: không có ảnh bìa riêng thì dùng dự phòng thống nhất (nền navy + logo tựa game), không mượn ảnh nền hero
        var cover = img && !/tournament-cover\.svg$/.test(img) ? img : '';
        var gl = gameLogos[t.game] || '';
        var dots = spotList.length > 1
            ? '<div class="hx-spot-dots" role="tablist" aria-label="Chọn giải">' + spotList.map(function (s, i) {
                return '<button type="button" role="tab" data-spot="' + i + '" class="' + (i === spotIdx ? 'active' : '') + '" aria-selected="' + (i === spotIdx) +
                    '" aria-label="Giải ' + (i + 1) + ': ' + esc(s.name) + '"></button>';
            }).join('') + '</div>' : '';
        // Chuyển giải: nội dung cũ thành lớp phủ mờ dần trên nội dung mới. Chiều cao thẻ cố định (CSS) nên trang không bị đẩy lên xuống.
        var ghost = null;
        if (!firstShow && auto !== undefined && !reduceMotion) {
            box.querySelectorAll('.hx-spot-ghost').forEach(function (g) { g.remove(); });
            ghost = document.createElement('div');
            ghost.className = 'hx-spot-ghost'; ghost.setAttribute('aria-hidden', 'true'); ghost.inert = true;
            while (box.firstChild) ghost.appendChild(box.firstChild);
        }
        box.innerHTML =
            (cover ? '<div class="hx-spot-cover" style="background-image:url(\'' + esc(cover).replace(/'/g, '%27') + '\')">'
                : '<div class="hx-spot-cover is-fallback">' + (gl ? '<img class="hx-spot-fb" src="' + esc(gl) + '" alt="">' : '<img class="hx-spot-fb" src="/images/logo-etoms.svg" alt="">')) +
            '<span class="badge ' + esc(t.statusClass || 'badge-soft') + '">' + esc(t.statusLabel || '') + '</span>' + dots +
            '<span class="hx-spot-game">' + esc(t.game || '') + '</span></div>' +
            '<div class="hx-spot-body">' +
            '<div class="hx-spot-k">' + (spotList.length > 1 ? 'Sắp khởi tranh · ' + (spotIdx + 1) + '/' + spotList.length : 'Giải sắp khởi tranh') + '</div>' +
            '<h2 class="hx-spot-name"><a href="/bracket/view.html?id=' + Number(t.tournamentId) + '" title="' + esc(t.name) + '">' + esc(t.name) + '</a></h2>' +
            '<div class="hx-spot-org">' + esc([t.organizingUnit, t.formatLabel].filter(Boolean).join(' · ')) + '</div>' +
            '<div class="hx-cd" role="timer" aria-live="off">' +
            ['ngày', 'giờ', 'phút', 'giây'].map(function (u, i) { return '<div><b data-cd="' + i + '">00</b><span>' + u + '</span></div>'; }).join('') + '</div>' +
            '<div class="hx-cd-at">Khai mạc ' + esc(Ui.fmtDateTime(t.startAt)) + (t.isOnline ? ' · Trực tuyến' : (t.region ? ' · ' + esc(t.region) : '')) + '</div>' +
            '<dl class="hx-spot-meta">' +
            '<div><dt>Số đội</dt><dd>' + Number(t.teams) + '/' + Number(t.maxTeams) + '</dd></div>' +
            '<div><dt>Lệ phí</dt><dd>' + esc(money(t.entryFee)) + '</dd></div>' +
            '<div><dt>Giải thưởng</dt><dd title="' + esc(t.prize || '') + '">' + esc(t.prize || 'Chưa công bố') + '</dd></div></dl>' +
            '<a class="btn btn-primary w-100" href="/bracket/view.html?id=' + Number(t.tournamentId) + '">Xem giải đấu</a>' +
            '</div>';
        box.hidden = false;
        document.getElementById('heroCarousel').classList.add('has-spot');
        if (firstShow && window.gsap && !reduceMotion)
            gsap.from(box.querySelectorAll('.hx-spot-cover, .hx-spot-body > *'), { opacity: 0, duration: 0.45, stagger: 0.04, ease: 'power2.out', clearProps: 'opacity' });
        var target = Ui.parseUtc(t.startAt).getTime();
        var cells = box.querySelectorAll('[data-cd]');
        function tick() {
            var s = Math.max(0, Math.floor((target - Date.now()) / 1000));
            var parts = [Math.floor(s / 86400), Math.floor(s % 86400 / 3600), Math.floor(s % 3600 / 60), s % 60];
            cells.forEach(function (c, i) { var v = pad2(parts[i]); if (c.textContent !== v) c.textContent = v; });
            if (s === 0 && cdTimer) { clearInterval(cdTimer); cdTimer = null; }
        }
        tick();
        cdTimer = setInterval(tick, 1000);
        if (ghost) {
            box.appendChild(ghost);
            ghost.getBoundingClientRect();   // chốt trạng thái đầu để hiệu ứng mờ dần chạy
            ghost.classList.add('out');
            setTimeout(function () { ghost.remove(); }, 700);
        }
    }

    // Cột trái: giải đang mở đăng ký, khai mạc sớm nhất lên trước.
    function renderRegistration(list) {
        var root = document.getElementById('reg-list');
        if (!root) return;
        var esc = Ui.escapeHtml;
        list = (list || []).slice(0, 5);
        if (!list.length) { root.innerHTML = emptyHtml('ti-clipboard-off', 'Chưa có giải nào đang mở đăng ký.'); return; }
        root.innerHTML = '<div class="ha-list">' + list.map(function (t) {
            var pct = t.maxTeams ? Math.min(100, Math.round(t.teams * 100 / t.maxTeams)) : 0;
            return '<a class="ha-reg" href="/bracket/view.html?id=' + Number(t.tournamentId) + '">' +
                '<span class="ha-reg-game">' + esc(t.game) + '</span>' +
                '<span class="ha-reg-name">' + esc(t.name) + '</span>' +
                '<span class="ha-reg-bar" aria-hidden="true"><span style="width:' + pct + '%"></span></span>' +
                '<span class="ha-reg-meta"><span>' + Number(t.teams) + '/' + Number(t.maxTeams) + ' đội</span>' +
                (t.regCloseAt ? '<span>Hạn ' + esc(fmtShort(t.regCloseAt)) + '</span>' : '') + '</span></a>';
        }).join('') + '</div>';
    }

    async function loadTournamentPanels() {
        var now = Date.now();
        // Lọc ngày khai mạc từ hôm nay ở máy chủ (tham số from, ngày UTC) — không lấy giải cũ đã quá ngày khai mạc
        // mà vẫn ở trạng thái "đã công bố" (ví dụ giải chưa đủ đội), nên danh sách luôn là giải sắp tới thật.
        var today = new Date().toISOString().slice(0, 10);
        var reg = [], up = [];
        try {
            var res = await Promise.all([
                Api.get('/api/tournaments?state=REGISTRATION&sort=START&pageSize=12').catch(function () { return null; }),
                Api.get('/api/tournaments?state=UPCOMING&sort=START&from=' + today + '&pageSize=12').catch(function () { return null; })
            ]);
            reg = (res[0] && res[0].data && res[0].data.items) || [];
            up = (res[1] && res[1].data && res[1].data.items) || [];
        } catch (e) { /* để trống */ }
        var seen = {};
        var future = up.concat(reg).filter(function (t) {
            var d = Ui.parseUtc(t.startAt);
            if (!d || d.getTime() <= now || seen[t.tournamentId]) return false;
            seen[t.tournamentId] = 1; return true;
        }).sort(function (a, b) { return Ui.parseUtc(a.startAt) - Ui.parseUtc(b.startAt); });
        renderSpotlight(future.slice(0, 3));
        // "Sắp diễn ra": toàn bộ giải sắp khởi tranh (tối đa 6), khai mạc sớm nhất lên trước
        tourLists.upcoming = future.slice(0, 6);
        renderTourSections();
        renderRegistration(reg.filter(function (t) { return t.registrationOpen; }));
    }

    // Cột phải: lịch thi đấu và kết quả lấy từ nhánh đấu công khai của các giải đang diễn ra.
    function teamName(t) { return t && t.name ? t.name : 'Chưa xác định'; }
    function matchRow(m, withScore) {
        var esc = Ui.escapeHtml;
        var aWin = m.winnerTeamId && m.teamA && m.winnerTeamId === m.teamA.teamId;
        var bWin = m.winnerTeamId && m.teamB && m.winnerTeamId === m.teamB.teamId;
        return '<a class="ha-match' + (m.status === 'LIVE' ? ' is-live' : '') + '" href="/match/detail.html?id=' + Number(m.matchId) + '">' +
            '<span class="ha-match-top"><span>' + esc(m.tournamentName) + '</span>' +
            (m.status === 'LIVE' ? '<span class="badge badge-live">Đang đấu</span>' : '<span>' + esc(fmtShort(m.scheduledAt)) + '</span>') + '</span>' +
            '<span class="ha-match-row' + (aWin ? ' win' : '') + '"><span>' + esc(teamName(m.teamA)) + '</span>' + (withScore ? '<b>' + (m.scoreA == null ? '–' : Number(m.scoreA)) + '</b>' : '') + '</span>' +
            '<span class="ha-match-row' + (bWin ? ' win' : '') + '"><span>' + esc(teamName(m.teamB)) + '</span>' + (withScore ? '<b>' + (m.scoreB == null ? '–' : Number(m.scoreB)) + '</b>' : '') + '</span>' +
            (withScore ? '' : '<span class="ha-match-foot">' + esc(m.label || '') + (m.bestOf ? ' · BO' + Number(m.bestOf) : '') + '</span>') +
            '</a>';
    }
    async function loadMatchPanels() {
        var sched = document.getElementById('sched-list'), results = document.getElementById('results-list');
        if (!sched || !results) return;
        var list = [];
        try {
            var res = await Api.get('/api/tournaments?state=ONGOING&pageSize=6');
            var tours = (res && res.data && res.data.items) || [];
            tourLists.ongoing = tours;
            renderTourSections();
            var views = await Promise.all(tours.slice(0, 4).map(function (t) {
                return Api.get('/api/tournaments/' + Number(t.tournamentId) + '/bracket-view').catch(function () { return null; });
            }));
            views.forEach(function (v) {
                var d = v && v.data;
                if (!d || !d.stages) return;
                d.stages.forEach(function (s) {
                    (s.nodes || []).forEach(function (n) {
                        if (!n.matchId || n.isBye || !n.teamA || !n.teamB || !n.teamA.teamId || !n.teamB.teamId) return;
                        n.tournamentName = d.tournamentName;
                        list.push(n);
                    });
                });
            });
        } catch (e) { /* để trống */ }
        if (tourLists.ongoing === null) { tourLists.ongoing = []; renderTourSections(); }
        var time = function (m) { var d = Ui.parseUtc(m.scheduledAt); return d ? d.getTime() : 0; };
        var upcoming = list.filter(function (m) { return m.status === 'LIVE' || m.status === 'READY' || m.status === 'PENDING'; })
            .sort(function (a, b) { return (b.status === 'LIVE') - (a.status === 'LIVE') || time(a) - time(b); }).slice(0, 4);
        var done = list.filter(function (m) { return m.status === 'VERIFIED' || m.status === 'WALKOVER'; })
            .sort(function (a, b) { return time(b) - time(a); }).slice(0, 4);
        sched.innerHTML = upcoming.length ? '<div class="ha-list">' + upcoming.map(function (m) { return matchRow(m, false); }).join('') + '</div>'
            : emptyHtml('ti-calendar-off', 'Chưa có trận nào đang chờ thi đấu.');
        results.innerHTML = done.length ? '<div class="ha-list">' + done.map(function (m) { return matchRow(m, true); }).join('') + '</div>'
            : emptyHtml('ti-flag-off', 'Chưa có kết quả trận nào được xác nhận.');
    }

    // Bảng xếp hạng: tối đa 3 tựa game nhiều giải nhất, mỗi game 5 đội đầu (điểm thành tích chỉ so trong cùng game).
    var rankGames = [], rankCurrent = 0;
    async function showRank(gameId) {
        var root = document.getElementById('rank-list');
        rankCurrent = gameId;
        document.querySelectorAll('#rank-games [data-game]').forEach(function (b) {
            var on = Number(b.dataset.game) === gameId;
            b.classList.toggle('active', on); b.setAttribute('aria-selected', on ? 'true' : 'false');
        });
        document.getElementById('rank-more').href = '/rankings/index.html?gameId=' + gameId;
        var rows = [];
        try { var res = await Api.get('/api/rankings?gameId=' + gameId); rows = (res && res.data) || []; } catch (e) { rows = []; }
        if (rankCurrent !== gameId) return;
        var esc = Ui.escapeHtml;
        root.innerHTML = rows.length ? '<ol class="ha-rank">' + rows.slice(0, 5).map(function (r) {
            var logo = Ui.safeUrl(r.logoUrl) ? '<img src="' + esc(Ui.safeUrl(r.logoUrl)) + '" alt="" loading="lazy">' : '<span class="ha-rank-ph">' + esc((r.teamTag || '?').substring(0, 2)) + '</span>';
            return '<li><a href="/team/details.html?id=' + Number(r.teamId) + '"><span class="ha-rank-no">' + Number(r.rank) + '</span>' + logo +
                '<span class="ha-rank-name" title="' + esc(r.teamName) + '">' + esc(r.teamName) + '</span><span class="ha-rank-pt">' + Math.round(Number(r.achievementPoint) || 0).toLocaleString('vi-VN') + '<small>điểm</small></span></a></li>';
        }).join('') + '</ol>' : emptyHtml('ti-trophy-off', 'Tựa game này chưa có đội nào có điểm thành tích.');
    }
    function renderRankTabs(games) {
        var tabs = document.getElementById('rank-games');
        if (!tabs) return;
        var top = (games || []).filter(function (g) { return Number(g.tournamentCount) > 0; })
            .sort(function (a, b) { return b.tournamentCount - a.tournamentCount; }).slice(0, 3);
        if (!top.length) { tabs.innerHTML = ''; document.getElementById('rank-list').innerHTML = emptyHtml('ti-trophy-off', 'Chưa có bảng xếp hạng.'); return; }
        var same = rankGames.length === top.length && rankGames.every(function (g, i) { return g.gameId === top[i].gameId; });
        rankGames = top;
        if (same && rankCurrent) return;
        tabs.innerHTML = top.map(function (g) {
            return '<button type="button" role="tab" data-game="' + Number(g.gameId) + '">' + Ui.escapeHtml(g.title) + '</button>';
        }).join('');
        showRank(top[0].gameId);
    }

    function pad2(n) { return String(n).padStart(2, '0'); }
    function fmtDate(iso) {
        var d = Ui.parseUtc(iso);
        return pad2(d.getDate()) + '/' + pad2(d.getMonth() + 1) + '/' + d.getFullYear();
    }


    // UC-46 — kênh đang phát trực tiếp; bấm vào mở đúng kênh đó ở tab "Trực tiếp" của giải.
    function renderLive(list) {
        var band = document.getElementById('live-band');
        var row = document.getElementById('live-row');
        if (!band || !row) return;
        band.classList.toggle('is-on', !!(list && list.length));
        if (!list || !list.length) { row.innerHTML = emptyHtml('ti-broadcast-off', 'Hiện chưa có kênh nào đang phát.'); return; }
        var esc = Ui.escapeHtml;
        var PF = { youtube: 'ti-brand-youtube', twitch: 'ti-brand-twitch', facebook: 'ti-brand-facebook' };
        row.innerHTML = '<div class="ha-list">' + list.slice(0, 4).map(function (l) {
            var pf = String(l.platformLabel || '').toLowerCase();
            return '<a class="live-card ha-live-item" href="/tournament/live.html?id=' + Number(l.tournamentId) + '&stream=' + Number(l.livestreamId) + '">' +
                '<span class="live-item-ic pf-' + esc(pf in PF ? pf : 'other') + '"><i class="ti ' + (PF[pf] || 'ti-broadcast') + '" aria-hidden="true"></i></span>' +
                '<span class="ha-live-t"><span class="live-card-title">' + esc(l.title) + '</span>' +
                '<span class="live-card-sub">' + esc(l.tournamentName) + ' · ' + esc(l.platformLabel) + '</span></span>' +
                '<span class="badge badge-live">Live</span></a>';
        }).join('') + '</div>';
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
        // Cột trái: danh sách gọn (logo, tên, hạng, giải đồng hành). Bấm mở hộp chi tiết nhà tài trợ (ui.js, data-sponsor).
        var seen = {};
        var html = '<div class="ha-list" id="sponsor-ul">' + list.filter(function (s) {
            var k = s.name + '|' + s.tournamentId; if (seen[k]) return false; seen[k] = 1; return true;
        }).map(function (s) {
            return '<a class="ha-sponsor" href="/bracket/view.html?id=' + Number(s.tournamentId) + '" data-sponsor="' + esc(s.name) + '" title="Xem chi tiết nhà tài trợ">' +
                logo(s, 'ha-sponsor-logo') +
                '<span class="ha-sponsor-t"><span class="ha-sponsor-name">' + esc(s.name) + '</span>' +
                '<span class="ha-sponsor-tour">' + esc(s.tournamentName) + '</span></span>' +
                '<span class="badge badge-gold">' + esc(s.tierLabel) + '</span></a>';
        }).join('') + '</div>';
        row.innerHTML = html;
        band.hidden = false;
        Ui.limitList(document.getElementById('sponsor-ul'), 5);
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
        // Tin không có ảnh: bìa chữ (nguồn tin + màu theo tin) thay vì lặp lại cùng một ảnh mẫu cho nhiều tin khác nhau.
        function cover(n) {
            var img = Ui.safeUrl(n.imageUrl);
            return img ? esc(img).replace(/'/g, '%27') : '';
        }
        function hue(n) { var s = String(n.title || ''), h = 0; for (var k = 0; k < s.length; k++) h = (h * 31 + s.charCodeAt(k)) >>> 0; return h % 4; }
        var lead = list[0];
        var rest = list.slice(1, 5);

        var leadHtml =
            '<a class="news-lead" href="' + esc(href(lead) || '/news/index.html') + '"' + target(lead) + ' style="color:inherit">' +
            (cover(lead)
                ? '<div class="news-cover" style="background-image:linear-gradient(180deg, rgba(10,14,23,.15), rgba(10,14,23,.75)), url(\'' + cover(lead) + '\')"><span class="news-cat">' + esc(lead.sourceName) + '</span></div>'
                : '<div class="news-cover news-ph news-ph-' + hue(lead) + '"><span class="news-ph-src">' + esc(lead.sourceName) + '</span><span class="news-cat">' + esc(lead.sourceName) + '</span></div>') +
            '<div class="news-lead-body">' +
            (lead.publishedAt ? '<div class="news-meta">' + fmtDate(lead.publishedAt) + '</div>' : '') +
            '<h3>' + esc(lead.title) + '</h3>' +
            (lead.summary ? '<p>' + esc(lead.summary) + '</p>' : '') +
            '</div></a>';

        var listHtml = '<div class="news-list">';
        rest.forEach(function (n, i) {
            listHtml +=
                '<a class="news-item" href="' + esc(href(n) || '/news/index.html') + '"' + target(n) + ' style="color:inherit">' +
                (cover(n)
                    ? '<span class="news-thumb" style="background-image:url(\'' + cover(n) + '\');background-size:cover;background-position:center;color:transparent"></span>'
                    : '<span class="news-thumb news-ph news-ph-' + hue(n) + '"><i class="ti ti-news" aria-hidden="true"></i></span>') +
                '<div><div class="news-cat-sm">' + esc(n.sourceName) + '</div><h4>' + esc(n.title) + '</h4></div></a>';
        });
        listHtml += '<a class="btn btn-ghost btn-sm mt-2" href="/news/index.html">Xem tất cả tin tức →</a></div>';

        root.innerHTML = '<div class="news-grid">' + leadHtml + listHtml + '</div>';
    }

    // Cột phải: 5 tin kế tiếp (không trùng 5 tin ở khối Tin tức giữa trang).
    function renderMoreNews(items) {
        var root = document.getElementById('hot-list');
        if (!root) return;
        var esc = Ui.escapeHtml;
        root.innerHTML = items.length ? '<ol class="nl-hot plain">' + items.map(function (n) {
            return '<li><a href="' + esc(n.readerUrl || '/news/index.html') + '"><span class="nl-hot-t">' + esc(n.title) + '</span>' +
                '<span class="nl-hot-m">' + esc(n.sourceName) + (n.publishedAt ? ' · ' + esc(fmtDate(n.publishedAt)) : '') + '</span></a></li>';
        }).join('') + '</ol>' : emptyHtml('ti-news-off', 'Chưa có thêm tin nào.');
    }

    async function loadNews() {
        try {
            var res = await Api.get('/api/news?pageSize=10');
            var items = res.items || [];
            renderNews(items.slice(0, 5));
            renderMoreNews(items.slice(5, 10));
        } catch (e) { renderNews([]); renderMoreNews([]); }
    }

    // Làm mới ngầm (thời gian thực 04/12): giải mới, livestream bắt đầu phát, nhà tài trợ, tin tức... đổi ở nơi khác
    // thì trang chủ tự cập nhật — số liệu đổi thẳng (không chạy lại hiệu ứng đếm), lỗi thoáng qua thì giữ nội dung.
    async function refreshSummary() {
        var summary;
        try { summary = await Api.get('/api/home/summary'); } catch (e) { return; }
        showTicker(summary.events);
        [['stat-tournaments', summary.stats.tournaments], ['stat-teams', summary.stats.teams],
            ['stat-players', summary.stats.players], ['stat-games', summary.stats.games]].forEach(function (s) {
            var el = document.getElementById(s[0]);
            if (!el) return;
            el.setAttribute('data-count', String(s[1] || 0));
            el.textContent = (s[1] || 0).toLocaleString('vi-VN');
        });
        renderFeatured(summary.featured, summary.games);
        renderTeams(summary.teams);
        renderGames(summary.games);
        renderSponsors(summary.sponsors);
        renderLive(summary.liveNow);
        renderRankTabs(summary.games);
        loadBanners();
        loadNews();
        loadTournamentPanels();
        loadMatchPanels();
    }

    document.addEventListener('DOMContentLoaded', async function () {
        wireHeroCarousel();
        loadBanners();   // không chờ: banner chậm cũng không giữ trang chủ
        loadTournamentPanels();   // khung đầu (giải sắp khởi tranh) + cột trái — chạy song song với tóm tắt trang chủ
        loadMatchPanels();        // cột phải: lịch thi đấu + kết quả
        var rankTabs = document.getElementById('rank-games');
        if (rankTabs) rankTabs.addEventListener('click', function (e) {
            var b = e.target.closest('[data-game]');
            if (b) showRank(Number(b.dataset.game));
        });
        try {
            var summary = await Api.get('/api/home/summary');
            showTicker(summary.events);
            setStat('stat-tournaments', summary.stats.tournaments);
            setStat('stat-teams', summary.stats.teams);
            setStat('stat-players', summary.stats.players);
            setStat('stat-games', summary.stats.games);

            renderFeatured(summary.featured, summary.games);
            renderTeams(summary.teams);
            renderGames(summary.games);
            loadNews();   // không chờ: tin báo lấy từ nguồn ngoài, chậm cũng không giữ trang chủ
            renderSponsors(summary.sponsors);
            renderLive(summary.liveNow);
            renderRankTabs(summary.games);
        } catch (e) {
            renderFeatured([]);
            renderTeams([]);
            renderGames([]);
            renderLive([]);
            renderRankTabs([]);
            loadNews();
        }
        wireReveal();
        animateCounters();
        if (window.EtomsLive) EtomsLive.watch(null, refreshSummary, { min: 8000 });   // chủ đề theo trang: layout.js LIST_TOPICS['/']
    });
})();
