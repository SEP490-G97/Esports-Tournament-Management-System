// "Layout" dùng chung cho mọi trang tĩnh: chèn nav.html/confirm-modal.html, bật theme-toggle,
// Mọi trang phải có sẵn <div id="site-header"></div> và <div id="confirm-modal-root"></div>,
// và nạp theo thứ tự: auth.js, api.js, ui.js, layout.js (theme-init.js nạp riêng trong <head>).
(function () {
    // ===== Quản trị viên chỉ dùng khu quản trị =====
    // Admin không có hồ sơ tuyển thủ / đội / giải: đăng nhập là vào thẳng Bảng quản trị, đầu trang chỉ còn mục
    // quản trị. Mở trang khác (trang chủ, hồ sơ...) thì đưa về Bảng quản trị. Trang đơn vị tổ chức vẫn mở được
    // vì Admin duyệt / đình chỉ đơn vị ở đó. Đây chỉ là điều hướng giao diện; quyền thật vẫn chặn ở API.
    var ADMIN_HOME = '/admin/index.html';
    // Trang xem công khai (chỉ đọc) Admin mở được từ trang quản trị: xem giải từ hồ sơ đơn vị, hồ sơ thành viên đơn vị,
    // đội, trận (góp ý 24/11: bấm "Xem" giải bị đẩy về Bảng điều khiển).
    var ADMIN_VIEW_PAGES = ['/bracket/view.html', '/tournament/participants.html', '/tournament/rulebook-history.html',
        '/tournament/standings.html', '/tournament/live.html', '/match/detail.html', '/team/details.html', '/profile/public.html'];
    function adminPathAllowed(path) {
        path = (path || '').toLowerCase();
        return ['/admin/', '/organization/', '/auth/', '/errors/', '/events/', '/news/'] /* admin bấm "Xem" tin ở trang quản trị tin tức */.some(function (p) { return path.indexOf(p) === 0; })
            || ADMIN_VIEW_PAGES.indexOf(path) >= 0;
    }
    function cachedRole() {
        // Chỉ tin vai trò đã lưu khi còn token đăng nhập (đăng xuất / hết phiên thì coi như khách).
        try { var u = window.Auth && Auth.getAccessToken() && Auth.getUser(); return u && u.role; } catch (e) { return null; }
    }
    // Chuyển ngay khi nạp script (dùng vai trò đã lưu lúc đăng nhập) để không thấy trang chủ nháy lên rồi mới chuyển.
    if (cachedRole() === 'ADMIN' && !adminPathAllowed(location.pathname)) { location.replace(ADMIN_HOME); return; }

    function applyAdminNav() {
        var nav = document.querySelector('#etomsNavCollapse nav');
        if (!nav || nav.dataset.admin === '1') return;
        nav.dataset.admin = '1';
        nav.innerHTML =
            // MỘT menu quản trị cho mọi trang admin (thay thanh tab riêng admin-nav của từng trang).
            '<a href="/admin/index.html" data-nav="admin/index">Tổng quan</a>' +
            '<a href="/admin/stats.html" data-nav="admin/stats">Thống kê</a>' +
            '<a href="/admin/user.html" data-nav="admin/user">Tài khoản</a>' +
            '<a href="/admin/news.html" data-nav="admin/news">Tin tức</a>' +
            '<a href="/admin/ads.html" data-nav="admin/ads">Quảng cáo</a>' +
            '<a href="/admin/games.html" data-nav="admin/games">Tựa game</a>' +
            '<a href="/admin/game-rules.html" data-nav="admin/game-rules">Luật game</a>' +
            '<a href="/organization/index.html" data-nav="organization">Đơn vị</a>' +
            '<a href="/admin/audit-log.html" data-nav="admin/audit-log">Nhật ký</a>';
        var header = document.querySelector('.etoms-nav');
        if (header) header.classList.add('nav-many');
        var brand = document.querySelector('.etoms-nav .brand');
        if (brand) brand.setAttribute('href', ADMIN_HOME);
        applyActiveNav();
    }

    // Mọi ô số điện thoại (type="tel"): chỉ nhận chữ số, tối đa 10 số, bàn phím số trên điện thoại (góp ý nhóm mục 25).
    // Máy chủ kiểm lại: đúng 10 số, bắt đầu bằng 0 (Utils/PhoneNumber.cs).
    function wirePhoneInputs() {
        document.querySelectorAll('input[type="tel"]').forEach(function (i) {
            i.maxLength = 10; i.inputMode = 'numeric'; i.pattern = '0[0-9]{9}';
            if (!i.placeholder) i.placeholder = 'Ví dụ: 0912345678';
        });
        document.addEventListener('input', function (e) {
            var i = e.target;
            if (!i || i.type !== 'tel') return;
            var digits = i.value.replace(/\D/g, '').slice(0, 10);
            if (digits !== i.value) i.value = digits;
        });
    }

    // Góp ý 09/12 → 12/12: ô nhập chữ có giới hạn chỉ hiện dòng báo khi người dùng đã gõ/dán tới giới hạn (tự gắn cả cho ô do trang vẽ sau).
    // Bỏ qua: ô ngày giờ / số, ô tìm kiếm / mật khẩu / email, ô giới hạn ngắn (< 20) hoặc rất lớn (dữ liệu ẩn), ô ghi data-no-counter.
    var COUNTER_SELECTOR = 'textarea[maxlength], input[maxlength]:not([type]), input[maxlength][type="text"]';
    function counterEligible(el) {
        if (el.dataset.charCounted || el.hasAttribute('data-no-counter') || el.readOnly) return false;
        if (el.classList.contains('dtf-text') || el.inputMode === 'numeric') return false;
        // Không báo gì ở trang đăng nhập/đăng ký và ô tìm kiếm, thanh lọc (giới hạn maxlength vẫn giữ)
        if (/^\/auth\//i.test(location.pathname)) return false;
        if (el.type === 'search' || el.closest('.filter-bar, .filter-search, .news-filters, [role="search"], .etoms-nav')) return false;
        var max = el.maxLength;
        return max >= 20 && max <= 50000;
    }
    function updateCounter(el) {
        var c = el._charCounter;
        if (!c) return;
        // Góp ý 12/12: không hiện bộ đếm thường trực (rối giao diện) — chỉ báo khi người dùng đã gõ/dán tới giới hạn.
        var n = (el.value || '').length, max = el.maxLength, full = n >= max;
        var text = 'Đã đạt giới hạn ' + max.toLocaleString('vi-VN') + ' ký tự';
        if (c.textContent !== text) c.textContent = text;
        c.hidden = !full;
        c.classList.toggle('full', full);
    }
    function attachCounter(el) {
        if (!counterEligible(el)) return;
        el.dataset.charCounted = '1';
        var c = document.createElement('div');
        c.className = 'char-count';
        c.hidden = true;
        c.setAttribute('aria-live', 'polite');
        el._charCounter = c;
        // Ô nằm trong hàng ngang (ô + nút gửi) thì đặt bộ đếm dưới cả hàng, không làm lệch hàng.
        var parent = el.parentElement, anchor = el;
        if (parent && parent.tagName !== 'LABEL') {
            var cs = getComputedStyle(parent);
            if ((cs.display.indexOf('flex') >= 0 && cs.flexDirection.indexOf('row') === 0) || cs.display.indexOf('grid') >= 0) anchor = parent;
        }
        anchor.insertAdjacentElement('afterend', c);
        updateCounter(el);
    }
    function scanCounters(root) {
        if (!root || !root.querySelectorAll) return;
        if (root.matches && root.matches(COUNTER_SELECTOR)) attachCounter(root);
        root.querySelectorAll(COUNTER_SELECTOR).forEach(attachCounter);
    }
    function wireCharCounters() {
        scanCounters(document.body);
        ['input', 'change', 'focusin'].forEach(function (ev) {
            document.addEventListener(ev, function (e) {
                var t = e.target;
                if (t && !t._charCounter && t.matches && t.matches(COUNTER_SELECTOR)) attachCounter(t);   // ô được đặt maxlength sau (hộp nhập lý do)
                if (t && t._charCounter) updateCounter(t);
            });
        });
        new MutationObserver(function (list) {
            list.forEach(function (m) { m.addedNodes.forEach(function (node) { if (node.nodeType === 1) scanCounters(node); }); });
        }).observe(document.body, { childList: true, subtree: true });
        // Trang điền sẵn giá trị bằng mã (form sửa) không phát sự kiện input: soát lại nhẹ mỗi giây.
        setInterval(function () {
            if (document.hidden) return;
            document.querySelectorAll('[data-char-counted]').forEach(updateCounter);
        }, 1000);
    }

    function applyActiveNav() {
        var path = location.pathname.toLowerCase();
        document.querySelectorAll('#etomsNavCollapse nav a[data-nav]').forEach(function (a) {
            var key = a.getAttribute('data-nav');
            var match = (key === 'home' && path === '/' ) ||
                (key !== 'home' && path.indexOf('/' + key) === 0);
            a.classList.toggle('active', match);
        });
    }

    function wireThemeToggle() {
        var btn = document.getElementById('theme-toggle');
        if (!btn) return;
        btn.addEventListener('click', function () {
            var isLight = document.documentElement.getAttribute('data-theme') === 'light';
            if (isLight) {
                document.documentElement.removeAttribute('data-theme');
                try { localStorage.setItem('etoms-theme', 'dark'); } catch (e) {}
            } else {
                document.documentElement.setAttribute('data-theme', 'light');
                try { localStorage.setItem('etoms-theme', 'light'); } catch (e) {}
            }
        });
    }

    // Người dùng hiện tại (JWT, auth.js) — dùng chung kết quả với trang qua Ui.currentUser().
    async function resolveCurrentUser() {
        var me = await Ui.currentUser();
        return me || { isAuthenticated: false };
    }

    async function wireAuthWidget() {
        var slot = document.getElementById('nav-auth-slot');
        if (!slot) return;
        // Đang ở chính trang Đăng nhập thì không hiện nút "Đăng nhập" trên đầu trang (bấm chỉ tải lại trang, dễ bấm nhầm
        // trong lúc đang đăng nhập — góp ý 28/11).
        var onLoginPage = /^\/auth\/login(\.html)?$/i.test(location.pathname);
        var loggedOutHtml = onLoginPage ? '' : '<a class="btn btn-primary nav-auth-login" href="/auth/login.html">Đăng nhập</a>';
        try {
            var me = await resolveCurrentUser();
            if (me.isAuthenticated && me.role === 'ADMIN') {
                // Vai trò lưu trong máy có thể cũ (vd vừa đổi tài khoản) — kiểm lại theo /me.
                if (!adminPathAllowed(location.pathname)) { location.replace(ADMIN_HOME); return me; }
                applyAdminNav();
            }
            if (me.isAuthenticated) {
                realtimeAuthReady();   // kết nối thời gian thực mở trước khi biết đã đăng nhập → mở lại kèm token
                renderUserDropdown(slot, me);
                wireNotificationBell(slot);
                await loadMyTeam(me);
                loadMyOrgRoles(me);
            } else {
                slot.innerHTML = loggedOutHtml;
            }
            applyRoleVisibility(me);
            return me;
        } catch (e) {
            slot.innerHTML = loggedOutHtml;
            applyRoleVisibility({ isAuthenticated: false });
            return { isAuthenticated: false };
        }
    }

    // Khung "Xin chào, X" giờ là 1 dropdown: bấm avatar/tên để mở, bên trong có "Đội của tôi"
    // (nối thẳng tới team/details.html?id=, hoặc báo "Không có đội" nếu chưa ở đội nào) + Đăng xuất.
    function renderUserDropdown(slot, me) {
        slot.innerHTML =
            '<div class="nav-user-dd" id="nav-user-dd">' +
            '  <button type="button" class="nav-user-trigger" id="nav-user-trigger" aria-expanded="false">' +
            '    <span class="av">' + Ui.avatarInner(me.avatarUrl, me.displayName) + '</span>' +
            '    <span><span class="nav-hello">Xin chào, </span><span class="who">' + Ui.escapeHtml(me.displayName || '') + '</span></span>' +
            '    <svg width="14" height="14" viewBox="0 0 24 24" fill="none" class="nav-user-caret"><path d="M6 9l6 6 6-6" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/></svg>' +
            '  </button>' +
            '  <div class="nav-user-menu" id="nav-user-menu">' +
            (me.role ? '    <span class="nav-user-role">' + Ui.escapeHtml(roleLabel(me.role)) + '</span>' : '') +
            (me.role === 'ORGANIZER' ? '    <div class="nav-user-orgs" id="nav-user-orgs"></div>' : '') +
            // Mục RIÊNG từng vai trò (PermissionMatrix) — đầu trang chỉ giữ mục chung. Mỗi việc một lối vào:
            // "Tạo giải mới" nằm ở trang Giải đấu của tôi; "Đơn của đội" ở Đơn đăng ký của tôi.
            (me.role === 'ADMIN'
                // Admin không có hồ sơ cá nhân: chỉ giữ đổi mật khẩu.
                ? '    <a class="nav-user-menu-item" href="/auth/change-password.html">Đổi mật khẩu</a>'
                : '    <a class="nav-user-menu-item" href="/profile/index.html">Hồ sơ cá nhân</a>') +
            (me.role === 'PLAYER'
                ? '    <a class="nav-user-menu-item nav-user-myteam" id="nav-user-myteam" href="/team/mine.html">Các đội của tôi</a>' +
                  '    <a class="nav-user-menu-item" href="/registration/mine.html">Đơn đăng ký của tôi</a>' +
                  '    <a class="nav-user-menu-item" href="/free-agent/index.html">Tìm đội / tìm thành viên</a>' : '') +
            (me.role === 'ORGANIZER'
                ? '    <a class="nav-user-menu-item" href="/registration/organizer.html">Giải đấu của tôi</a>' +
                  '    <a class="nav-user-menu-item" href="/referee/index.html">Trận tôi làm trọng tài</a>' +
                  '    <a class="nav-user-menu-item" href="/result/disputes.html">Tranh chấp</a>' +
                  '    <a class="nav-user-menu-item" href="/organization/index.html?mine=1">Đơn vị tổ chức của tôi</a>' +
                  '    <a class="nav-user-menu-item" href="/marketing/tools.html">Công cụ truyền thông</a>' : '') +

            '    <div class="nav-user-menu-sep"></div>' +
            '    <a class="nav-user-menu-item" href="#" id="nav-logout">Đăng xuất</a>' +
            '  </div>' +
            '</div>';

        var trigger = document.getElementById('nav-user-trigger');
        var menu = document.getElementById('nav-user-menu');
        trigger.addEventListener('click', function (e) {
            e.stopPropagation();
            var open = menu.classList.toggle('show');
            trigger.setAttribute('aria-expanded', open ? 'true' : 'false');
        });
        document.addEventListener('click', function (e) {
            if (!menu.classList.contains('show')) return;
            if (!menu.contains(e.target) && e.target !== trigger) {
                menu.classList.remove('show');
                trigger.setAttribute('aria-expanded', 'false');
            }
        });
        document.getElementById('nav-logout').addEventListener('click', function (e) {
            e.preventDefault();
            Auth.logout('/');                                  // thu hồi refresh token, xóa cookie, về trang chủ
        });
    }

    // Chuông thông báo (bảng Notification, API /api/notifications). Thông báo mới tới ngay qua SignalR (connectRealtime);
    // vẫn hỏi lại máy chủ mỗi 60 giây làm dự phòng.
    // Bấm một thông báo: đánh dấu đã đọc rồi mở liên kết của nó (nếu có).
    function wireNotificationBell(slot) {
        var wrap = document.createElement('div');
        wrap.className = 'nav-bell';
        wrap.innerHTML =
            '<button type="button" class="nav-bell-btn" id="nav-bell-btn" aria-expanded="false" aria-label="Thông báo" title="Thông báo">' +
            '  <svg width="18" height="18" viewBox="0 0 24 24" fill="none"><path d="M6 9a6 6 0 1 1 12 0c0 4.5 1.8 6.3 2.5 7H3.5C4.2 15.3 6 13.5 6 9Z" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><path d="M10 19.5a2.2 2.2 0 0 0 4 0" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>' +
            '  <span class="nav-bell-count" id="nav-bell-count" hidden>0</span>' +
            '</button>' +
            '<div class="nav-bell-menu" id="nav-bell-menu" role="dialog" aria-label="Thông báo">' +
            '  <div class="nav-bell-head"><b>Thông báo <span class="nav-bell-unread" id="nav-bell-unread" hidden></span></b><button type="button" class="nav-bell-readall" id="nav-bell-readall"><i class="ti ti-checks" aria-hidden="true"></i>Đánh dấu đã đọc hết</button></div>' +
            '  <div class="nav-bell-tabs" role="tablist" aria-label="Lọc thông báo">' +
            '    <button type="button" role="tab" class="on" data-f="all" aria-selected="true">Tất cả</button>' +
            '    <button type="button" role="tab" data-f="unread" aria-selected="false">Chưa đọc</button>' +
            '    <button type="button" role="tab" data-f="dispute" aria-selected="false">Tranh chấp</button>' +
            '    <button type="button" role="tab" data-f="tour" aria-selected="false">Giải đấu</button>' +
            '  </div>' +
            '  <div class="nav-bell-list" id="nav-bell-list"><div class="nav-bell-empty">Đang tải…</div></div>' +
            '  <button type="button" class="nav-bell-more" id="nav-bell-more" hidden>Xem thêm</button>' +
            '</div>';
        slot.insertBefore(wrap, slot.firstChild);

        var btn = document.getElementById('nav-bell-btn'), menu = document.getElementById('nav-bell-menu');
        var list = document.getElementById('nav-bell-list'), more = document.getElementById('nav-bell-more');
        var countEl = document.getElementById('nav-bell-count');
        var page = 1, items = [];

        function setCount(n) {
            countEl.hidden = !n;
            countEl.textContent = n > 99 ? '99+' : String(n);
            btn.setAttribute('aria-label', n ? 'Thông báo, ' + n + ' chưa đọc' : 'Thông báo');
            var hu = document.getElementById('nav-bell-unread');
            if (hu) { hu.hidden = !n; hu.textContent = n > 99 ? '99+' : String(n); }
        }
        function when(iso) {
            var d = new Date(/Z$|[+-]\d\d:\d\d$/.test(iso) ? iso : iso + 'Z');
            if (isNaN(d.getTime())) return '';
            var mins = Math.round((Date.now() - d.getTime()) / 60000);
            if (mins < 1) return 'Vừa xong';
            if (mins < 60) return mins + ' phút trước';
            if (mins < 1440) return Math.floor(mins / 60) + ' giờ trước';
            return d.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit', year: 'numeric' });
        }
        // 12/12: biểu tượng theo loại (NotificationType) + bộ lọc nhanh trên danh sách đã tải (không đổi API)
        var TYPE = {
            REGISTRATION: ['ti-clipboard-check', 'reg'], CHECKIN_REMINDER: ['ti-alarm', 'warn'], MATCH_RESULT: ['ti-scoreboard', 'ok'],
            DISPUTE: ['ti-gavel', 'bad'], PENALTY: ['ti-alert-triangle', 'warn'], NEWS: ['ti-news', 'info'], SYSTEM: ['ti-bell', 'sys']
        };
        var GROUP = { dispute: ['DISPUTE', 'PENALTY'], tour: ['REGISTRATION', 'MATCH_RESULT', 'CHECKIN_REMINDER', 'NEWS'] };
        var filter = 'all';
        function shown(n) {
            if (filter === 'unread') return !n.isRead;
            if (GROUP[filter]) return GROUP[filter].indexOf(n.notificationType) >= 0;
            return true;
        }
        function render() {
            if (!items.length) { list.innerHTML = '<div class="nav-bell-empty"><i class="ti ti-bell-off" aria-hidden="true"></i>Chưa có thông báo nào.</div>'; return; }
            var vis = items.filter(shown);
            if (!vis.length) {
                list.innerHTML = '<div class="nav-bell-empty"><i class="ti ti-filter-off" aria-hidden="true"></i>' +
                    (filter === 'unread' ? 'Bạn đã đọc hết thông báo.' : 'Không có thông báo thuộc mục này') +
                    (!more.hidden ? '<small>Bấm "Xem thêm" để tải thông báo cũ hơn.</small>' : '') + '</div>';
                return;
            }
            list.innerHTML = vis.map(function (n) {
                var ty = TYPE[n.notificationType] || TYPE.SYSTEM;
                return '<button type="button" class="nav-bell-item' + (n.isRead ? '' : ' unread') + '" data-id="' + n.notificationId + '">' +
                    '<span class="ic ic-' + ty[1] + '" aria-hidden="true"><i class="ti ' + ty[0] + '"></i></span>' +
                    '<span class="c"><span class="t">' + Ui.escapeHtml(n.title || '') + '</span>' +
                    (n.body ? '<span class="b">' + Ui.escapeHtml(n.body) + '</span>' : '') +
                    '<span class="w">' + when(n.sentAt) + (n.linkUrl ? ' · <span class="go">Mở trang →</span>' : '') + '</span></span>' +
                    (n.isRead ? '' : '<span class="dot" aria-label="Chưa đọc"></span>') + '</button>';
            }).join('');
        }
        async function load(reset) {
            if (reset) { page = 1; items = []; }
            try {
                var res = await Api.get('/api/notifications?page=' + page + '&pageSize=10');
                items = items.concat(res.items || []);
                setCount(res.unread || 0);
                more.hidden = items.length >= (res.total || 0);
                render();
            } catch (e) { list.innerHTML = '<div class="nav-bell-empty">Không tải được thông báo.</div>'; }
        }
        async function poll() {
            if (document.hidden) return;
            try { setCount((await Api.get('/api/notifications/unread-count')).unread || 0); } catch (e) { }
        }
        function close() { menu.classList.remove('show'); btn.setAttribute('aria-expanded', 'false'); }

        btn.addEventListener('click', function (e) {
            e.stopPropagation();
            var open = menu.classList.toggle('show');
            btn.setAttribute('aria-expanded', open ? 'true' : 'false');
            if (open) load(true);
        });
        document.addEventListener('click', function (e) { if (menu.classList.contains('show') && !wrap.contains(e.target)) close(); });
        document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && menu.classList.contains('show')) { close(); btn.focus(); } });
        more.addEventListener('click', function (e) { e.stopPropagation(); page++; load(false); });
        wrap.querySelector('.nav-bell-tabs').addEventListener('click', function (e) {
            var b = e.target.closest('[data-f]');
            if (!b) return;
            e.stopPropagation();
            filter = b.dataset.f;
            wrap.querySelectorAll('.nav-bell-tabs [data-f]').forEach(function (x) { var on = x === b; x.classList.toggle('on', on); x.setAttribute('aria-selected', on ? 'true' : 'false'); });
            render();
        });
        document.getElementById('nav-bell-readall').addEventListener('click', async function (e) {
            e.stopPropagation();
            try { await Api.post('/api/notifications/read-all', {}); } catch (err) { return; }
            items.forEach(function (n) { n.isRead = true; });
            setCount(0);
            render();
        });
        list.addEventListener('click', async function (e) {
            var el = e.target.closest('.nav-bell-item');
            if (!el) return;
            var n = items.find(function (x) { return x.notificationId === Number(el.dataset.id); });
            if (!n) return;
            if (!n.isRead) {
                try { await Api.post('/api/notifications/' + n.notificationId + '/read', {}); n.isRead = true; } catch (err) { }
                setCount(Math.max(0, items.filter(function (x) { return !x.isRead; }).length));
                poll();
                render();
            }
            // Chỉ mở liên kết nội bộ (bắt đầu bằng một dấu /).
            if (!n.linkUrl || !/^\/(?!\/)/.test(n.linkUrl)) return;
            // Đang đứng đúng trang đích (vd trang trận, bấm thông báo chat): chỉ đổi #… thì trình duyệt không tải lại,
            // nên báo cho trang tự cuộn tới khung tương ứng.
            var u = new URL(n.linkUrl, location.origin);
            if (u.pathname === location.pathname && u.search === location.search) {
                close();
                if (u.hash && u.hash !== location.hash) location.hash = u.hash;
                else if (u.hash) window.dispatchEvent(new HashChangeEvent('hashchange'));
                else location.reload();
                return;
            }
            location.href = n.linkUrl;
        });

        poll();
        // Dự phòng khi không giữ được kết nối thời gian thực: vẫn hỏi lại mỗi 60 giây, và hỏi ngay khi quay lại tab.
        setInterval(poll, 60 * 1000);
        document.addEventListener('visibilitychange', function () { if (!document.hidden) poll(); });
        // Thời gian thực (góp ý 28/11): có thông báo mới là máy chủ đẩy tới ngay, không cần tải lại trang.
        onRealtime("notify", function (n) {
                poll();
                if (menu.classList.contains('show')) load(true);
                showNotifyToast(n);
                // Trang đang mở có thể tự làm mới dữ liệu của mình (vd trang trận khi có kết quả / tranh chấp mới).
                try { window.dispatchEvent(new CustomEvent('etoms:notify', { detail: n })); } catch (e) { }
        });
        onRealtime("_reconnected", poll);
    }

    // ---------- Thông báo thời gian thực (SignalR, Hubs/NotificationHub.cs) ----------
    var SIGNALR_SRC = '/lib/signalr/signalr.min.js';
    function loadScriptOnce(src) {
        return new Promise(function (resolve, reject) {
            if (window.signalR) return resolve();
            var s = document.createElement('script');
            s.src = src; s.async = true; s.crossOrigin = 'anonymous';
            s.onload = function () { resolve(); };
            s.onerror = function () { reject(new Error('load')); };
            document.head.appendChild(s);
        });
    }
    function tokenExpiry(t) {
        try { return (JSON.parse(atob(t.split('.')[1].replace(/-/g, '+').replace(/_/g, '/'))).exp || 0) * 1000; } catch (e) { return 0; }
    }
    // Token truy cập chỉ sống 15 phút: sắp hết thì làm mới trước khi (kết nối lại) hub.
    async function freshToken() {
        var t = Auth.getAccessToken();
        if (!t || tokenExpiry(t) - Date.now() < 60 * 1000) { try { t = await Auth.refresh(); } catch (e) { } }
        return t || '';
    }
    // Một kết nối SignalR dùng chung cho cả trang: "notify" (chuông, chỉ khi đã đăng nhập) và "changed" (dữ liệu vừa đổi,
    // mọi người kể cả khách — Hubs/LiveChangeInterceptor.cs). Không kết nối được thì chuông vẫn hỏi định kỳ như cũ.
    var rt = { conn: null, handlers: {}, started: false };
    function onRealtime(event, fn) {
        (rt.handlers[event] = rt.handlers[event] || []).push(fn);
        if (rt.conn && event.charAt(0) !== '_') rt.conn.on(event, fn);
        startRealtime();
    }
    function fireRealtime(event) { (rt.handlers[event] || []).forEach(function (fn) { try { fn(); } catch (e) { } }); }
    async function startRealtime() {
        if (rt.started) return;
        rt.started = true;
        if (!('WebSocket' in window) || !window.Auth) return;
        try { await loadScriptOnce(SIGNALR_SRC); } catch (e) { return; }   // không tải được thư viện: dùng hỏi định kỳ
        if (!window.signalR) return;
        var conn = new signalR.HubConnectionBuilder()
            .withUrl('/hubs/notifications', { accessTokenFactory: async function () { var t = Auth.getAccessToken() ? await freshToken() : ''; rt.authed = !!t; return t; } })
            .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
            .configureLogging(signalR.LogLevel.None)
            .build();
        rt.conn = conn;
        Object.keys(rt.handlers).forEach(function (ev) {
            if (ev.charAt(0) !== '_') rt.handlers[ev].forEach(function (fn) { conn.on(ev, fn); });
        });
        conn.onreconnected(function () { fireRealtime('_reconnected'); });
        // Mất hẳn kết nối (máy chủ khởi động lại, mạng rớt lâu): thử lại sau 30 giây.
        conn.onclose(function () { if (rt.restarting) { rt.restarting = false; start(); } else setTimeout(start, 30 * 1000); });
        async function start() {
            try {
                await conn.start();
                // Đăng nhập xác nhận xong trong lúc đang kết nối (token rỗng): mở lại ngay kèm token.
                if (rt.wantAuth && !rt.authed && Auth.getAccessToken()) { rt.restarting = true; conn.stop(); return; }
                fireRealtime('_connected');
            } catch (e) { setTimeout(start, 30 * 1000); }
        }
        start();
    }

    // Trang mở kết nối ngay khi tải (khách cũng nhận "changed"), lúc đó có thể chưa có token (phiên theo tab đang làm mới).
    // Biết chắc đã đăng nhập mà kết nối đang là "khách" thì mở lại kèm token — để nhận "notify" và bình luận livestream.
    function realtimeAuthReady() {
        rt.wantAuth = true;
        var c = rt.conn;
        if (!c || rt.authed || !Auth.getAccessToken()) return;
        if (c.state === 'Connected') { rt.restarting = true; c.stop(); }
    }

    // ---------- Dữ liệu tự cập nhật, không phải tải lại trang (góp ý 04/12) ----------
    // Ai đó lưu thay đổi (trọng tài điểm danh / nhập tỉ số, BTC duyệt đơn, đội trưởng báo cáo...) → máy chủ phát "changed"
    // kèm chủ đề như "match:171", "tournament:40". Trang đang xem đúng trận / giải / đội đó tự lấy lại dữ liệu:
    //  - trang có đăng ký EtomsLive.watch(chủ đề, hàm tải) → gọi hàm tải, vẽ lại tại chỗ, giữ nguyên vị trí cuộn;
    //  - trang khác → tự tải lại trang, TRỪ khi người dùng đang gõ dở / mở hộp thoại: khi đó hiện nút "Cập nhật".
    var liveWatchers = [];
    var formDirty = false;
    window.EtomsLive = {
        // topics: null = theo mã trên địa chỉ trang; hoặc mảng như ['match:*'] (mọi trận) / ['match:12', 'tournament:3'].
        // opts.whileTyping: vẫn gọi khi người dùng đang gõ (vd phòng chờ chỉ thêm tin nhắn, không đụng ô đang gõ).
        // opts.guard: phần tử / bộ chọn chứa form — có ô đã sửa dở thì chờ, gõ xong / lưu xong mới tự vẽ lại.
        // opts.min: khoảng tối thiểu giữa 2 lần gọi (ms); mặc định 4 giây nếu nghe theo loại ('x:*'), còn lại gọi ngay.
        watch: function (topics, refresh, opts) {
            liveWatchers.push({ topics: topics, refresh: refresh, whileTyping: !!(opts && opts.whileTyping), min: opts && opts.min != null ? opts.min : null, guard: opts && opts.guard });
        },
        // Dùng chung kết nối cho tính năng khác (bình luận livestream): nghe sự kiện, gọi hàm của hub,
        // và chạy lại việc cần làm mỗi lần (kết nối lại) — vd vào lại nhóm "stream:{id}".
        on: function (event, fn) { onRealtime(event, fn); },
        onConnected: function (fn) {
            onRealtime('_connected', fn); onRealtime('_reconnected', fn);
            if (rt.conn && rt.conn.state === 'Connected') { try { fn(); } catch (e) { } }
        },
        invoke: function () {
            var args = Array.prototype.slice.call(arguments);
            startRealtime();
            return new Promise(function (resolve, reject) {
                var waited = 0;
                (function attempt() {
                    if (rt.conn && rt.conn.state === 'Connected') { rt.conn.invoke.apply(rt.conn, args).then(resolve, reject); return; }
                    if ((waited += 250) > 15000) { reject(new Error('Mất kết nối tới máy chủ. Vui lòng thử lại.')); return; }
                    setTimeout(attempt, 250);
                })();
            });
        }
    };
    function pageTopics() {
        var q = new URLSearchParams(location.search), p = location.pathname.toLowerCase(), t = [];
        function add(type, v) { v = parseInt(v, 10); if (v > 0) t.push(type + ':' + v); }
        add('match', q.get('matchId')); add('tournament', q.get('tournamentId')); add('team', q.get('teamId'));
        add('registration', q.get('registrationId')); add('dispute', q.get('disputeId'));
        var id = q.get('id');
        if (id) {
            if (p.indexOf('/match/') === 0) add('match', id);
            else if (p.indexOf('/team/') === 0) add('team', id);
            else if (p.indexOf('/organization/') === 0) add('organization', id);
            else if (p === '/result/dispute.html') add('dispute', id);
            else if (p === '/profile/public.html') add('account', id);
        }
        add('tournament', tournamentIdOfPage());
        // Trang danh sách (không có mã trên địa chỉ): nghe theo LOẠI dữ liệu đang hiển thị (góp ý 04/12: mọi trang đều tự cập nhật).
        if (!t.length && LIST_TOPICS[p]) t = LIST_TOPICS[p].slice();
        return t;
    }
    var HOME_TOPICS = ['tournament:*', 'livestream:*', 'contentitem:*', 'tournamentsponsor:*', 'systembanner:*', 'systemannouncement:*', 'team:*', 'game:*'];
    var LIST_TOPICS = {
        '/': HOME_TOPICS, '/index.html': HOME_TOPICS,
        '/tournament/index.html': ['tournament:*', 'registration:*'],
        '/team/index.html': ['team:*', 'teammember:*'],
        '/news/index.html': ['contentitem:*'],
        '/organization/index.html': ['organization:*', 'organizationmember:*'],
        '/result/disputes.html': ['dispute:*'],
        '/result/history.html': ['matchreport:*', 'match:*', 'dispute:*'],
        '/registration/organizer.html': ['tournament:*', 'registration:*'],
        '/admin/index.html': ['account:*', 'organization:*', 'tournament:*', 'contentitem:*'],
        '/admin/user.html': ['account:*'],
        '/admin/news.html': ['contentitem:*'],
        '/admin/games.html': ['game:*'],
        '/admin/game-rules.html': ['game:*', 'gameruleset:*', 'gamemap:*', 'gameposition:*'],
        '/admin/ads.html': ['systembanner:*', 'systemannouncement:*', 'promotionlink:*'],
        '/admin/stats.html': ['tournament:*', 'account:*', 'team:*', 'match:*']
        // /profile/index.html tự nghe đúng tài khoản của mình (profile.js) — trước 23/12 nghe 'account:*' nên ai đăng nhập
        // (ghi LastLoginAt) cũng làm trang hồ sơ tự tải lại.
    };
    function topicHit(want, got) {
        return want.some(function (w) { return got.indexOf(w) >= 0; });
    }
    function focusEditing() {
        var a = document.activeElement;
        return !!(a && (a.isContentEditable || (/^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName) && a.type !== 'button' && a.type !== 'submit')));
    }
    // Đang mở hộp thoại: modal Bootstrap (.modal.show) hoặc hộp xác nhận/nhập của ETOMS (#etoms-modal = .modal-overlay.show).
    // Trước 22/12 chỉ dò .modal.show nên lúc đang mở "Loại X khỏi đội?" trang vẫn có thể bị tải lại ngầm.
    function dialogOpen() { return !!document.querySelector('.modal.show, .modal-overlay.show'); }
    // Không có nút "Có dữ liệu mới" (góp ý 04/12: "như chat — có là tự lên"). Lúc không vẽ lại được ngay (đang gõ, form
    // đang điền dở) thì CHỜ rồi tự cập nhật; hỏi lại mỗi 2 giây.
    var waitTimer = null;
    function retryLater(got) {
        liveQueue = got.concat(liveQueue);
        clearTimeout(waitTimer);
        waitTimer = setTimeout(flushLive, 2000);
    }
    // Form đang điền dở = có gõ SAU lần lưu thành công gần nhất (form gửi bằng JS không phát sự kiện submit).
    var lastInputAt = 0;
    var lastForm = null;
    function typedSinceSave() { return lastInputAt > ((Api.lastWriteAt && Api.lastWriteAt()) || 0); }
    // Form vừa gõ còn khác giá trị ban đầu (chưa gửi, chưa xóa) — tải lại / vẽ lại sẽ mất chữ.
    // Vùng soạn thảo (thể lệ — contenteditable) không phải ô của form: gõ vào đó sau lần lưu gần nhất = đang soạn dở.
    // Trước 23/12 chỉ xét form → BTC đang soạn thể lệ mà bấm ra ngoài (nút In đậm...) lúc có đội gửi đơn là trang tự tải lại, mất chữ.
    var lastEditable = null, editableAt = 0;
    function editableDirtyNow() {
        return !!lastEditable && document.contains(lastEditable) && editableAt > ((Api.lastWriteAt && Api.lastWriteAt()) || 0);
    }
    function formDirtyNow() {
        return editableDirtyNow() || (formDirty && typedSinceSave() && !!lastForm && document.contains(lastForm) && formDirtyIn(lastForm));
    }
    var liveQueue = [], liveTimer = null, livePendingHidden = false;
    // Ô nhập trong vùng này đã bị sửa so với lúc vẽ (so với defaultValue) — vẽ lại sẽ mất chữ đang nhập.
    function formDirtyIn(root) {
        root = typeof root === 'string' ? document.querySelector(root) : root;
        if (!root) return false;
        return Array.prototype.some.call(root.querySelectorAll('input, textarea, select'), function (el) {
            if (el.type === 'checkbox' || el.type === 'radio') return el.checked !== el.defaultChecked;
            if (el.tagName === 'SELECT') { var d = 0; for (var i = 0; i < el.options.length; i++) if (el.options[i].defaultSelected) { d = i; break; } return !el.multiple && el.options.length > 0 && el.selectedIndex !== d; }
            if (el.type === 'file') return !!(el.files && el.files.length);
            if (el.type === 'hidden' || el.type === 'button' || el.type === 'submit') return false;
            return el.value !== el.defaultValue;
        });
    }
    function guardHasEditable(guard) {
        var root = typeof guard === 'string' ? document.querySelector(guard) : guard;
        return !!root && editableDirtyNow() && root.contains(lastEditable);
    }
    function runWatcher(w, got) {
        // Đang điền dở form / soạn dở thể lệ trong vùng: chờ xong rồi tự cập nhật.
        if (w.guard && typedSinceSave() && (formDirtyIn(w.guard) || guardHasEditable(w.guard))) { retryLater(got); return; }
        if (!w.whileTyping && (focusEditing() || dialogOpen())) {
            liveQueue = got.concat(liveQueue); clearTimeout(liveTimer); liveTimer = setTimeout(flushLive, 1500); return;
        }
        w.last = Date.now();
        if (Api.clearCache) Api.clearCache();
        try { var r = w.refresh(got); if (r && r.catch) r.catch(function () { }); } catch (e) { }
    }
    function onChanged(msg) {
        var got = (msg && msg.topics) || [];
        if (!got.length) return;
        liveQueue = liveQueue.concat(got);
        clearTimeout(liveTimer);
        liveTimer = setTimeout(flushLive, 400);   // gộp các thay đổi đến sát nhau (vd lưu trận + thông báo)
    }
    function flushLive() {
        var got = liveQueue; liveQueue = [];
        if (!got.length) return;
        if (document.hidden) { liveQueue = got; livePendingHidden = true; return; }   // quay lại tab mới cập nhật
        // Đang gõ / đang mở hộp thoại: chưa vẽ lại (mất chữ đang gõ), thử lại sau.
        var typing = focusEditing() || dialogOpen();
        var mine = pageTopics(), handled = false, deferred = false;
        liveWatchers.forEach(function (w) {
            var want = w.topics || mine;
            if (!want.length || !topicHit(want, got)) return;
            handled = true;
            if (typing && !w.whileTyping) { deferred = true; return; }
            // Trang nghe theo loại (vd mọi giải 'tournament:*') nhận tín hiệu rất thường xuyên: gọi lại tối đa 1 lần / 4 giây,
            // lần dồn sau chạy trễ một nhịp — dữ liệu cuối cùng vẫn mới, nhưng không gọi API dồn dập.
            var gap = w.min != null ? w.min : (want.some(function (x) { return /:\*$/.test(x); }) ? 4000 : 0);
            var wait = gap - (Date.now() - (w.last || 0));
            if (wait > 0) {
                w.pendingGot = (w.pendingGot || []).concat(got);
                if (!w.timer) w.timer = setTimeout(function () { w.timer = null; var g = w.pendingGot || []; w.pendingGot = null; runWatcher(w, g); }, wait);
                return;
            }
            runWatcher(w, got);
        });
        if (deferred) {
            liveQueue = got.concat(liveQueue);
            clearTimeout(liveTimer);
            liveTimer = setTimeout(flushLive, 1500);
            return;
        }
        if (handled || !mine.length || !topicHit(mine, got)) return;
        // Chính tab này vừa lưu: trang đã tự vẽ lại sau thao tác, không tải lại (khỏi mất dòng "Đã lưu").
        if (Api.lastWriteAt && Date.now() - Api.lastWriteAt() < 3000) return;
        // Đang gõ / form điền dở: tải lại sẽ mất chữ → chờ (không hiện nút), xong là tự tải lại.
        if (typing || formDirtyNow()) { retryLater(got); return; }
        // Chống tải lại dồn dập (nhiều người thao tác liên tục): mỗi trang tự tải lại tối đa 1 lần / 15 giây — lần sau CHỜ đủ 15 giây rồi tự tải.
        var lastAuto = 0;
        try { lastAuto = Number(sessionStorage.getItem("etoms-live-reload:" + location.pathname + location.search)) || 0; } catch (e) { }
        if (Date.now() - lastAuto < 15000) {
            liveQueue = got.concat(liveQueue); clearTimeout(waitTimer); waitTimer = setTimeout(flushLive, 15000 - (Date.now() - lastAuto) + 50); return;
        }
        try {
            sessionStorage.setItem("etoms-live-reload:" + location.pathname + location.search, String(Date.now()));
            sessionStorage.setItem("etoms-live-scroll", JSON.stringify({ u: location.pathname + location.search, y: window.scrollY }));
        } catch (e) { }
        location.reload();
    }
    // Sau khi trang tự tải lại để lấy dữ liệu mới: đưa về đúng chỗ người dùng đang đọc (nội dung vẽ bằng JS nên thử vài nhịp).
    function restoreLiveScroll() {
        var s = null;
        try { s = JSON.parse(sessionStorage.getItem("etoms-live-scroll") || "null"); sessionStorage.removeItem("etoms-live-scroll"); } catch (e) { }
        if (!s || s.u !== location.pathname + location.search || !(s.y > 0)) return;
        var moved = false;
        window.addEventListener("wheel", function () { moved = true; }, { once: true, passive: true });
        window.addEventListener("touchstart", function () { moved = true; }, { once: true, passive: true });
        [200, 600, 1200, 2000, 3000].forEach(function (ms) {
            setTimeout(function () { if (!moved && Math.abs(window.scrollY - s.y) > 4) window.scrollTo(0, s.y); }, ms);
        });
    }
    function initLiveUpdates() {
        restoreLiveScroll();
        document.addEventListener('input', function (e) {
            lastInputAt = Date.now();
            var t = e.target;
            if (t && t.isContentEditable) { lastEditable = t.closest('[contenteditable="true"]') || t; editableAt = lastInputAt; }
            var f = t && t.closest && t.closest('form');
            if (f) { formDirty = true; lastForm = f; }
        }, true);
        document.addEventListener('submit', function () { formDirty = false; }, true);
        document.addEventListener('visibilitychange', function () {
            if (!document.hidden && livePendingHidden) { livePendingHidden = false; flushLive(); }
        });
        onRealtime('changed', onChanged);
        // Nối lại sau khi mất kết nối: thay đổi trong lúc mất không tới được → báo cho mọi hàm tải của trang như vừa có
        // thay đổi (đi đúng đường thường: đang gõ thì chờ). Trang không đăng ký hàm tải thì thôi, không tải lại cả trang.
        onRealtime('_reconnected', function () {
            var topics = [];
            liveWatchers.forEach(function (w) { topics = topics.concat(w.topics || pageTopics()); });
            if (topics.length) onChanged({ topics: topics });
        });
    }
    // Thẻ nhỏ ở góc màn hình khi có thông báo mới; bấm vào mở liên kết (nếu là trang trong ETOMS).
    function showNotifyToast(n) {
        if (!n || !n.title) return;
        var host = document.getElementById('etoms-toasts');
        if (!host) {
            host = document.createElement('div');
            host.id = 'etoms-toasts';
            host.className = 'etoms-toasts';
            host.setAttribute('aria-live', 'polite');
            document.body.appendChild(host);
        }
        var link = n.linkUrl && /^\/(?!\/)/.test(n.linkUrl) ? n.linkUrl : null;
        var t = document.createElement(link ? 'a' : 'div');
        t.className = 'etoms-toast';
        if (link) t.href = link;
        t.innerHTML = '<span class="etoms-toast-head">Thông báo mới' + (n.count > 1 ? ' (' + Number(n.count) + ')' : '') + '</span>' +
            '<span class="etoms-toast-title">' + Ui.escapeHtml(n.title) + '</span>' +
            (n.body ? '<span class="etoms-toast-body">' + Ui.escapeHtml(n.body) + '</span>' : '');
        host.appendChild(t);
        while (host.children.length > 3) host.removeChild(host.firstChild);
        setTimeout(function () { t.classList.add('out'); setTimeout(function () { if (t.parentNode) t.parentNode.removeChild(t); }, 400); }, 7000);
    }

    // Nhớ tạm trong tab (sessionStorage) những câu hỏi lặp lại MỖI lần chuyển trang — database ở xa nên mỗi câu
    // tốn ~0,7 s. Khóa gắn với tài khoản; hết hạn thì hỏi lại máy chủ. Trình duyệt chặn bộ nhớ thì bỏ qua (vẫn chạy đúng).
    function cacheGet(key) {
        try {
            var raw = sessionStorage.getItem('etoms-cache:' + key);
            if (!raw) return null;
            var v = JSON.parse(raw);
            return v && v.exp > Date.now() ? v.val : null;
        } catch (e) { return null; }
    }
    function cacheSet(key, val, ttlMs) {
        try { sessionStorage.setItem('etoms-cache:' + key, JSON.stringify({ val: val, exp: Date.now() + ttlMs })); } catch (e) { }
    }

    // Góp ý GVHD 30/11 (kiểm lại 03/12) "chuyển trang chưa hiển thị dữ liệu mới": giá trị nhớ trong tab chỉ để HIỆN NGAY
    // khi mở trang; trang LUÔN hỏi lại máy chủ ngay sau đó và vẽ lại nếu đã khác (vd người khác vừa mời mình vào đội,
    // Admin vừa duyệt đơn vị). Trước đây nhớ 60 giây – 10 phút nên thay đổi do người khác làm không hiện khi chuyển trang.
    async function freshValue(key, fetcher, render) {
        var last = cacheGet(key);
        if (last !== null) render(last);
        try {
            var now = await fetcher();
            cacheSet(key, now, 30 * 60 * 1000);
            if (JSON.stringify(now) !== JSON.stringify(last)) render(now);
        } catch (e) { /* lỗi mạng: giữ giá trị đang hiện */ }
    }

    async function loadMyTeam(me) {
        var box = document.getElementById('nav-user-myteam');
        if (!box) return;
        // Một tài khoản có thể ở nhiều đội (mỗi tựa game một đội) nên chỉ hiện SỐ đội;
        // bấm vào mở trang /team/mine.html liệt kê đủ. Lỗi thì giữ nguyên link, không có số.
        await freshValue('my-team-count:' + (me && me.userId),
            async function () { var teams = await Api.get('/api/teams/my-teams'); return Array.isArray(teams) ? teams.length : 0; },
            function (count) { box.innerHTML = 'Các đội của tôi <span class="badge badge-soft">' + count + '</span>'; });
    }

    // Góp ý 22/11 "chưa có chỗ nào hiển thị rõ đang ở role nào": Ban tổ chức thấy vai trò của mình trong từng đơn vị
    // (Chủ nhiệm / Điều hành giải / Truyền thông / Trọng tài) ngay trong menu tài khoản.
    async function loadMyOrgRoles(me) {
        var box = document.getElementById('nav-user-orgs');
        if (!box) return;
        await freshValue('my-org-roles:' + (me && me.userId),
            async function () {
                var res = await Api.get('/api/organizations/mine');
                return (res.data || []).filter(function (o) { return o.memberStatus === 'ACTIVE'; })
                    .map(function (o) { return { id: o.organizationId, name: o.name, role: o.roleLabel }; });
            },
            function (list) {
                box.innerHTML = list.length
                    ? list.map(function (o) {
                        return '<a class="nav-user-org" href="/organization/details.html?id=' + Number(o.id) + '" title="Vai trò của bạn trong đơn vị này">' +
                            '<b>' + Ui.escapeHtml(o.role) + '</b><span>' + Ui.escapeHtml(o.name) + '</span></a>';
                    }).join('')
                    : '<span class="nav-user-org muted">Chưa thuộc đơn vị nào — chưa tạo được giải</span>';
            });
    }

    function roleLabel(role) {
        return { ADMIN: 'Quản trị viên', ORGANIZER: 'Ban tổ chức', PLAYER: 'Tuyển thủ' }[role] || role;
    }

    // Hiện mục menu theo vai trò (data-roles trong nav.html): "auth" = đã đăng nhập, còn lại là danh
    // sách Role (vd "ORGANIZER" cho hàng đợi tranh chấp RES-06 — PermissionMatrix: Admin không có). Mặc định các mục này ẩn bằng CSS
    // để không hiện rồi mất khi /me chạy xong. Chỉ là gợi ý hiển thị: quyền thật vẫn chặn ở API/trang đích.
    function applyRoleVisibility(me) {
        document.documentElement.setAttribute('data-role', me.isAuthenticated ? (me.role || 'PLAYER') : 'GUEST');
        var extra = 0;
        document.querySelectorAll('#etomsNavCollapse nav a[data-roles]').forEach(function (a) {
            var roles = a.getAttribute('data-roles').split(',');
            var ok = !!me.isAuthenticated && (roles.indexOf('auth') >= 0 || roles.indexOf(me.role) >= 0);
            a.classList.toggle('role-visible', ok);
            if (ok) extra++;
        });
        // Ban tổ chức/Admin có thêm mục menu: nới khung header để menu nằm trên một dòng.
        var header = document.querySelector('.etoms-nav');
        var adminNav = document.querySelector('#etomsNavCollapse nav[data-admin="1"]');
        if (header) header.classList.toggle('nav-many', extra >= 2 || !!adminNav);
    }

    // Footer dùng chung cho mọi trang chưa có footer riêng (trang chủ giữ footer của nó).
    async function injectFooter() {
        if (document.querySelector('.site-footer')) return;
        if (cachedRole() === 'ADMIN') return;   // chân trang toàn liên kết trang người chơi — Admin không dùng
        var holder = document.createElement('div');
        holder.id = 'site-footer';
        var main = document.querySelector('main');
        if (main && main.parentNode) main.parentNode.insertBefore(holder, main.nextSibling);
        else document.body.appendChild(holder);
        await injectPartial('/partials/footer.html', 'site-footer');
    }

    // Thanh tab trong một giải đấu (giống các nền tảng esports): tab công khai cho mọi người,
    // tab quản lý chỉ hiện khi tài khoản là ban tổ chức của giải (API publish-status trả 200).
    var TOUR_PUBLIC = [
        ['/bracket/view.html', 'Tổng quan'],
        ['/tournament/participants.html', 'Đội tham dự'],
        ['/tournament/bracket.html', 'Nhánh đấu'],
        ['/tournament/standings.html', 'Bảng xếp hạng'],
        ['/tournament/rulebook-history.html', 'Thể lệ'],
        ['/tournament/live.html', 'Trực tiếp']
    ];
    // Menu của Ban tổ chức chia nhóm (hiện thành cột bên trái trên máy tính).
    var TOUR_ORGANIZER_GROUPS = [
        ['Điều hành giải', [
            ['/tournament/manage.html', 'Trạng thái & xuất bản'],
            ['/tournament/dashboard.html', 'Bảng điều hành'],
            ['/registration/review.html', 'Đơn đăng ký', 'tournamentId'],
            ['/bracket/manage.html', 'Chia nhánh'],
            ['/tournament/schedule.html', 'Lịch thi đấu'],
            ['/tournament/referees.html', 'Trọng tài'],
            ['/tournament/livestreams.html', 'Livestream'],
            ['/tournament/stage-transition.html', 'Chuyển vòng'],
            ['/tournament/news.html', 'Tin tức giải'],
            ['/tournament/discipline.html', 'Kỷ luật'],
            ['/tournament/audit-log.html', 'Nhật ký giải']
        ]],
        ['Cấu hình giải', [
            ['/tournament/edit.html', 'Sửa thông tin & thể lệ'],
            ['/tournament/sponsors.html', 'Nhà tài trợ'],
            ['/tournament/clone.html', 'Nhân bản'],
            ['/tournament/cancel.html', 'Hủy giải']
        ]]
    ];

    function tournamentIdOfPage() {
        var path = location.pathname.toLowerCase();
        var q = new URLSearchParams(location.search);
        if (path === '/registration/review.html') return q.get('tournamentId');
        if ((path.indexOf('/tournament/') === 0 && path !== '/tournament/index.html') || path === '/bracket/manage.html' || path === '/bracket/view.html' || path === '/bracket/tiebreaker.html') return q.get('id');
        return null;
    }

    async function wireTournamentNav(me) {
        var id = parseInt(tournamentIdOfPage(), 10);
        var main = document.querySelector('main');
        if (!id || !main) return;
        var isOrganizer = false;
        var orgKey = null, needRecheck = false;
        if (me && me.isAuthenticated && (me.role === 'ORGANIZER' || me.role === 'ADMIN')) {
            // Menu trái của BTC hiện ngay theo giá trị nhớ trong tab (không chờ ~0,7 s hỏi máy chủ), rồi hỏi lại máy chủ
            // ngay sau đó và vẽ lại menu nếu quyền đã đổi (góp ý 03/12: chuyển trang phải thấy dữ liệu mới).
            orgKey = 'is-organizer:' + me.userId + ':' + id;
            var cached = cacheGet(orgKey);
            if (cached !== null) { isOrganizer = cached; needRecheck = true; }
            else {
                try { await Api.get('/api/tournaments/' + id + '/publish-status'); isOrganizer = true; } catch (e) { isOrganizer = false; }
                cacheSet(orgKey, isOrganizer, 30 * 60 * 1000);
            }
        }
        var path = location.pathname.toLowerCase();
        function link(item) {
            var href = item[0] + '?' + (item[2] || 'id') + '=' + id;
            return '<a href="' + href + '"' + (path === item[0] ? ' class="active" aria-current="page"' : '') + '>' + Ui.escapeHtml(item[1]) + '</a>';
        }

        // Phần đầu trang (link quay lại + tiêu đề) giữ nguyên ở trên; menu chèn ngay sau.
        var head = main.querySelector(':scope > .page-head') ||
            Array.prototype.find.call(main.children, function (el) { return el.querySelector && el.querySelector('.page-head'); });

        // MỌI người xem cùng một kiểu: cột menu bên trái + nội dung bên phải (màn hẹp thì menu thành thanh cuộn ngang
        // ở trên). Khách/tuyển thủ chỉ có nhóm "Xem công khai"; Ban tổ chức của giải có thêm nhóm điều hành + cấu hình.
        var aside = document.createElement('nav');
        aside.className = 'tour-sidenav';
        aside.setAttribute('aria-label', 'Điều hướng trong giải');
        function asideHtml(org) {
            return '<div class="grp"><div class="grp-title">Xem công khai</div>' + TOUR_PUBLIC.map(link).join('') + '</div>' +
                (org ? TOUR_ORGANIZER_GROUPS.map(function (g) {
                    return '<div class="grp"><div class="grp-title">' + Ui.escapeHtml(g[0]) + '</div>' + g[1].map(link).join('') + '</div>';
                }).join('') : '');
        }
        aside.innerHTML = asideHtml(isOrganizer);
        if (needRecheck) {
            // Lỗi mạng (status 0) thì giữ menu đang hiện; máy chủ trả lời từ chối mới ẩn nhóm điều hành.
            Api.get('/api/tournaments/' + id + '/publish-status')
                .then(function () { return true; }, function (e) { return (e && e.status) ? false : null; })
                .then(function (fresh) {
                    if (fresh === null) return;
                    cacheSet(orgKey, fresh, 30 * 60 * 1000);
                    if (fresh !== isOrganizer) { isOrganizer = fresh; aside.innerHTML = asideHtml(fresh); }
                });
        }
        var content = document.createElement('div');
        content.className = 'tour-content';
        var shell = document.createElement('div');
        shell.className = 'tour-shell';
        shell.appendChild(aside);
        shell.appendChild(content);

        // Chuyển mọi phần tử SAU tiêu đề vào cột nội dung (giữ nguyên phần tử, id, sự kiện đã gắn).
        var start = head ? head.nextSibling : main.firstChild;
        while (start && start.classList && start.classList.contains('back-link')) start = start.nextSibling;
        var moving = [];
        for (var node = start; node; node = node.nextSibling) moving.push(node);
        moving.forEach(function (n) { content.appendChild(n); });
        main.appendChild(shell);

        var active = aside.querySelector('a.active');
        if (active && active.scrollIntoView && window.matchMedia('(max-width: 991.98px)').matches)
            active.scrollIntoView({ block: 'nearest', inline: 'center' });
    }

    // Nút "← Quay lại" cho mọi trang chưa có sẵn link quay lại: đi từ trang khác trong web thì về trang
    // trước (giữ bộ lọc/vị trí cuộn), mở thẳng link thì về trang chủ.
    var NO_BACK = ['/', '/index.html', '/auth/login.html', '/auth/register.html', '/admin/index.html'];   // trang chủ của khách/người chơi và của Admin
    function injectBackLink() {
        var main = document.querySelector('main');
        if (!main || NO_BACK.indexOf(location.pathname.toLowerCase()) >= 0 || main.querySelector('.back-link')) return;
        var link = document.createElement('a');
        link.className = 'back-link back-link-auto';
        link.href = cachedRole() === 'ADMIN' ? ADMIN_HOME : '/';
        link.textContent = '← Quay lại';
        link.addEventListener('click', function (e) {
            var fromHere = false;
            try { fromHere = !!document.referrer && new URL(document.referrer).origin === location.origin; } catch (err) { }
            if (fromHere && history.length > 1) { e.preventDefault(); history.back(); }
        });
        main.insertBefore(link, main.firstChild);
    }

    // "Đang tải..." trong khung rỗng có vòng xoay nhỏ (trang JS thay nội dung khi tải xong).
    function markLoadingStates() {
        document.querySelectorAll('.empty h3').forEach(function (h) {
            if (/^Đang tải/.test((h.textContent || '').trim())) h.parentElement.classList.add('is-loading');
        });
    }

    // Hộp thoại của hệ thống thay cho confirm()/alert()/prompt() mặc định của trình duyệt:
    //   await etomsConfirm('...', { title, okText })            -> true/false
    //   await etomsAlert('...', { title })                       -> (đóng)
    //   await etomsPrompt('...', { title, placeholder, defaultValue, required, minLength, maxLength,
    //                             pattern, patternMessage, okText }) -> chuỗi đã trim, hoặc null nếu Hủy
    var pending = null;   // { resolve, kind, opts }
    function wireConfirmModal() {
        var overlay = document.getElementById('etoms-modal');
        if (!overlay) return;
        var title = document.getElementById('etoms-modal-title');
        var msg = document.getElementById('etoms-modal-msg');
        var field = document.getElementById('etoms-modal-field');
        var input = document.getElementById('etoms-modal-input');
        var error = document.getElementById('etoms-modal-error');
        var okBtn = document.getElementById('etoms-modal-ok');
        var cancelBtn = document.getElementById('etoms-modal-cancel');

        function finish(result) {
            overlay.classList.remove('show');
            if (pending) { var p = pending; pending = null; p.resolve(result); }
        }
        function cancel() {
            if (!pending) return;
            finish(pending.kind === 'confirm' ? false : pending.kind === 'prompt' ? null : undefined);
        }
        function validate(value, o) {
            if (o.required !== false && !value) return 'Vui lòng nhập nội dung.';
            if (value && o.minLength && value.length < o.minLength) return 'Cần ít nhất ' + o.minLength + ' ký tự.';
            if (value && value.length > (o.maxLength || 500)) return 'Tối đa ' + (o.maxLength || 500) + ' ký tự.';
            if (value && o.pattern && !o.pattern.test(value)) return o.patternMessage || 'Giá trị không hợp lệ.';
            return '';
        }
        okBtn.addEventListener('click', function () {
            if (!pending) return;
            if (pending.kind !== 'prompt') { finish(pending.kind === 'confirm' ? true : undefined); return; }
            var value = input.value.trim();
            var err = validate(value, pending.opts);
            error.textContent = err;
            if (err) { input.focus(); return; }
            finish(value);
        });
        cancelBtn.addEventListener('click', cancel);
        overlay.addEventListener('click', function (e) { if (e.target === overlay) cancel(); });
        document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && overlay.classList.contains('show')) cancel(); });
        input.addEventListener('input', function () { error.textContent = ''; });

        function open(kind, message, opts) {
            opts = opts || {};
            if (pending) cancel();
            return new Promise(function (resolve) {
                pending = { resolve: resolve, kind: kind, opts: opts };
                title.textContent = opts.title || (kind === 'alert' ? 'Thông báo' : kind === 'prompt' ? 'Nhập thông tin' : 'Xác nhận');
                msg.textContent = message || '';
                field.hidden = kind !== 'prompt';
                cancelBtn.hidden = kind === 'alert';
                okBtn.textContent = opts.okText || (kind === 'alert' ? 'Đóng' : 'Đồng ý');
                error.textContent = '';
                if (kind === 'prompt') {
                    input.value = opts.defaultValue || '';
                    input.placeholder = opts.placeholder || '';
                    input.maxLength = opts.maxLength || 500;
                    input.rows = opts.multiline === false ? 1 : 3;
                }
                overlay.classList.add('show');
                (kind === 'prompt' ? input : okBtn).focus();
            });
        }

        // Dùng cho hành động điều khiển bằng JS (nút gọi fetch): await etomsConfirm('...')
        window.etomsConfirm = function (message, opts) { return open('confirm', message, opts); };
        window.etomsAlert = function (message, opts) { return open('alert', message, opts); };
        window.etomsPrompt = function (message, opts) { return open('prompt', message, opts); };

        // Link tệp riêng tư: <a href="/api/.../file" data-private-file="ten-tep.jpg"> — tải kèm token.
        document.addEventListener('click', async function (e) {
            var link = e.target.closest && e.target.closest('a[data-private-file]');
            if (!link) return;
            e.preventDefault();
            try {
                await Api.openFile(link.getAttribute('href'), link.dataset.privateFile);
            } catch (err) {
                window.etomsAlert(err.message || 'Không mở được tệp.', { title: 'Không mở được tệp' });
            }
        });

        // Vẫn hỗ trợ <form data-confirm="..."> submit thuần (không qua fetch), y hệt bản cũ.
        document.addEventListener('submit', function (e) {
            var form = e.target;
            if (form.dataset && form.dataset.confirm && !form.dataset.confirmed) {
                e.preventDefault();
                window.etomsConfirm(form.dataset.confirm).then(function (ok) {
                    if (ok) { form.dataset.confirmed = '1'; form.submit(); }
                });
            }
        });
    }

    // Đổi số này mỗi khi sửa partials/*.html để trình duyệt không dùng bản menu cũ đã nhớ.
    var PARTIAL_VERSION = 'pf-20261213';
    async function injectPartial(url, targetId) {
        var target = document.getElementById(targetId);
        if (!target) return;
        try {
            var res = await fetch(url + '?v=' + PARTIAL_VERSION);
            target.innerHTML = await res.text();
        } catch (e) { /* thiếu nav/modal vẫn chạy tiếp được, không chặn trang */ }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        // Trang nào quên chỗ chứa hộp thoại thì tự tạo, để mọi trang đều dùng được etomsConfirm/Prompt/Alert.
        if (!document.getElementById('confirm-modal-root')) {
            var modalRoot = document.createElement('div');
            modalRoot.id = 'confirm-modal-root';
            document.body.appendChild(modalRoot);
        }
        await Promise.all([
            injectPartial('/partials/nav.html', 'site-header'),
            injectPartial('/partials/confirm-modal.html', 'confirm-modal-root')
        ]);
        if (cachedRole() === 'ADMIN') applyAdminNav(); // không để thanh menu công khai nháy lên với Admin
        applyActiveNav();
        injectBackLink();
        wirePhoneInputs();
        wireCharCounters();
        wireThemeToggle();
        wireConfirmModal();
        injectFooter();
        var mePromise = wireAuthWidget();
        document.dispatchEvent(new CustomEvent('etoms:layout-ready'));
        initLiveUpdates();
        wireTournamentNav(await mePromise);
    });

    // layout.js nạp ở cuối <body>, trước script trang (defer): lúc này khung "Đang tải..." còn nguyên.
    markLoadingStates();
})();

// Góp ý GVHD 30/11 "sang trang mới thì dữ liệu phải cập nhật luôn, không phải đợi tải lại": trình duyệt hiện lại trang
// từ bộ nhớ (bfcache) khi bấm Quay lại / Tiến tới — trang đó mang dữ liệu cũ, nên tải lại để lấy dữ liệu mới.
// (Quay lại mà trang không nằm trong bfcache thì trang chạy lại từ đầu và tự hỏi máy chủ — không cần làm gì thêm.)
window.addEventListener('pageshow', function (e) {
    if (e.persisted) location.reload();
});
