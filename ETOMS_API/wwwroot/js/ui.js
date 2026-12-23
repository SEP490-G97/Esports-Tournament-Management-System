// Tiện ích dùng chung cho mọi trang tĩnh: thoát HTML, hiện alert/toast, gán lỗi theo field.
var Ui = (function () {
    function escapeHtml(s) {
        if (s === null || s === undefined) return '';
        return String(s)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function safeUrl(value) {
        if (!value) return '';
        try {
            var url = new URL(value, location.origin);
            return url.protocol === 'http:' || url.protocol === 'https:' ? url.href : '';
        } catch (e) {
            return '';
        }
    }

    // Ảnh đại diện trong ô tròn: có ảnh thì hiện ảnh, không thì chữ cái đầu tên.
    function avatarInner(url, name) {
        var src = safeUrl(url);
        if (src) return '<img class="av-img" src="' + escapeHtml(src) + '" alt="" loading="lazy">';
        var n = (name || '?').trim();
        return escapeHtml((n.length > 0 ? n.substring(0, 1) : '?').toUpperCase());
    }

    // containerEl: phần tử chứa alert (thường là 1 <div id="flash"></div> đầu trang/khối).
    function showAlert(containerEl, type, message) {
        if (!containerEl) return;
        var kind = type === 'success' ? 'success' : type === 'warning' ? 'warning' : 'danger';
        containerEl.innerHTML = '<div class="alert alert-' + kind + '">' + escapeHtml(message) + '</div>';
    }

    function clearAlert(containerEl) {
        if (containerEl) containerEl.innerHTML = '';
    }

    // form: phần tử <form>/<div> chứa các span lỗi field, mỗi span có data-field-error="TenField".
    function clearFieldErrors(form) {
        if (!form) return;
        form.querySelectorAll('[data-field-error]').forEach(function (el) { el.textContent = ''; });
    }

    function applyFieldErrors(form, fieldErrors) {
        if (!form || !fieldErrors) return;
        Object.keys(fieldErrors).forEach(function (key) {
            var el = form.querySelector('[data-field-error="' + key + '"]');
            if (!el) return;
            var v = fieldErrors[key];
            el.textContent = Array.isArray(v) ? v[0] : v;
        });
    }

    // Ô bị trình duyệt chặn khi bấm gửi (required, min, max, minlength, pattern...): bong bóng của trình duyệt tự tắt sau
    // vài giây và theo ngôn ngữ máy, nên ghi thêm câu tiếng Việt ngay dưới ô (góp ý 08/12: bấm Lưu không thấy báo gì).
    function nativeInvalidMessage(el) {
        var v = el.validity;
        if (v.valueMissing) return el.tagName === 'SELECT' ? 'Vui lòng chọn một mục.' : 'Vui lòng nhập ô này.';
        if (v.rangeUnderflow) return 'Giá trị nhỏ nhất là ' + el.min + '.';
        if (v.rangeOverflow) return 'Giá trị lớn nhất là ' + el.max + '.';
        if (v.tooShort) return 'Cần ít nhất ' + el.minLength + ' ký tự (hiện có ' + el.value.length + ').';
        if (v.tooLong) return 'Tối đa ' + el.maxLength + ' ký tự.';
        if (v.typeMismatch) return el.type === 'email' ? 'Email chưa đúng định dạng.' : el.type === 'url' ? 'Liên kết chưa đúng định dạng (bắt đầu bằng https://).' : 'Giá trị chưa đúng định dạng.';
        if (v.badInput || v.stepMismatch) return 'Vui lòng nhập số nguyên hợp lệ.';
        if (v.patternMismatch) return el.title || 'Giá trị chưa đúng định dạng.';
        return '';
    }
    document.addEventListener('invalid', function (e) {
        var el = e.target, box = el && el.closest ? el.closest('.field, .mb-3') : null;
        var span = box && box.querySelector('[data-field-error]');
        if (span && !span.textContent) span.textContent = nativeInvalidMessage(el);
    }, true);

    // Người dùng sửa lại ô nào thì xóa ngay lỗi đang hiện dưới ô đó, không đợi bấm Lưu lần nữa.
    // Nghe ở pha capture nên chạy TRƯỚC handler của trang: trang nào tự kiểm khi gõ vẫn gán lại lỗi được.
    document.addEventListener('input', function (e) {
        var box = e.target && e.target.closest ? e.target.closest('.field, .mb-3') : null;
        if (!box) return;
        box.querySelectorAll('[data-field-error]').forEach(function (el) { if (el.textContent) el.textContent = ''; });
    }, true);

    function qs(name) {
        return new URLSearchParams(location.search).get(name);
    }

    function qsInt(name) {
        var v = qs(name);
        var n = v !== null ? parseInt(v, 10) : NaN;
        return isNaN(n) ? null : n;
    }

    // Người dùng hiện tại (đăng nhập thật, JWT) hoặc null nếu là khách. Không chuyển trang.
    // Kết quả có: isAuthenticated, userId, accountId, displayName, fullName, role.
    // Gọi nhiều lần trong 1 trang (nav + trang) chỉ hỏi máy chủ 1 lần.
    var mePromise = null;
    function currentUser() {
        if (!mePromise) {
            mePromise = (async function () {
                if (!(window.Auth && typeof Auth.tryGetMe === 'function')) return null;
                var me = await Auth.tryGetMe();
                if (!me) return null;
                me.isAuthenticated = true;
                me.userId = me.accountId = me.id;
                me.displayName = me.fullName = me.name;
                return me;
            })();
        }
        return mePromise.then(function (me) { return me ? Object.assign({}, me) : null; });
    }

    var ROLE_LABELS = { PLAYER: 'tuyển thủ', ORGANIZER: 'Ban tổ chức', ADMIN: 'Quản trị viên' };

    // Sai vai trò: báo ngay tại trang (trước đây âm thầm chuyển về trang chủ, người dùng tưởng lỗi).
    function showRoleNotice(roles, me) {
        var main = document.querySelector('main');
        if (!main) return;
        var allowed = roles.map(function (r) { return ROLE_LABELS[r] || r; }).join(' hoặc ');
        main.innerHTML = '<div class="card-etoms" style="margin-top:24px"><div class="empty">' +
            '<h3>Trang này dành cho tài khoản ' + escapeHtml(allowed) + '</h3>' +
            '<p>Bạn đang đăng nhập với vai trò ' + escapeHtml(ROLE_LABELS[me.role] || me.role) +
            ' nên không dùng được chức năng này.</p>' +
            '<a class="btn btn-primary mt-3" href="/">Về trang chủ</a></div></div>';
    }

    // Bắt buộc đăng nhập: khách thì chuyển sang trang đăng nhập kèm returnUrl và trả về null.
    // roles (tùy chọn): chỉ cho phép các vai trò này; sai vai trò thì hiện thông báo tại trang, trả về null.
    async function requireAuth(roles) {
        var me = await currentUser();
        if (!me && window.Auth && Auth.serverUnavailable && Auth.serverUnavailable()) {
            // 22/12: mất kết nối máy chủ / CSDL thì KHÔNG đẩy về trang đăng nhập (phiên vẫn còn), báo tại trang và tự tải lại.
            var main = document.querySelector('main');
            if (main) main.innerHTML = '<div class="card-etoms" style="margin-top:24px"><div class="empty">' +
                '<h3>Chưa tải được trang</h3><p>Máy chủ tạm thời không kết nối được. Trang sẽ tự tải lại sau ít giây.</p>' +
                '<button type="button" class="btn btn-primary mt-3" onclick="location.reload()">Tải lại ngay</button></div></div>';
            setTimeout(function () { location.reload(); }, 10000);
            return null;
        }
        if (!me) {
            var returnUrl = encodeURIComponent(location.pathname + location.search);
            location.href = '/auth/login.html?returnUrl=' + returnUrl;
            return null;
        }
        if (roles && roles.length && roles.indexOf(me.role) < 0) { showRoleNotice(roles, me); return null; }
        return me;
    }

    // Flash message xuyên trang (thay TempData["ThanhCong"]/["LoiChung"] cũ): đặt trước khi
    // điều hướng sang trang khác (vd sau khi Disband), đọc 1 lần rồi tự xoá ở trang đích.
    function setFlash(message, type) {
        try { sessionStorage.setItem('etoms-flash', JSON.stringify({ message: message, type: type || 'success' })); } catch (e) {}
    }

    function consumeFlash(containerEl) {
        try {
            var raw = sessionStorage.getItem('etoms-flash');
            if (!raw) return;
            sessionStorage.removeItem('etoms-flash');
            var f = JSON.parse(raw);
            showAlert(containerEl, f.type, f.message);
        } catch (e) {}
    }

    // Máy chủ trả giờ UTC KHÔNG có hậu tố Z (cột DATETIME của MySQL). new Date(chuỗi) sẽ hiểu nhầm thành giờ máy
    // người xem (lệch 7 tiếng ở VN) — mọi trang hiển thị ngày giờ nên đi qua hai hàm này.
    function parseUtc(v) {
        if (!v) return null;
        if (v instanceof Date) return v;
        var s = String(v);
        var hasZone = /Z$|[+-]\d\d:?\d\d$/.test(s);
        var hasTime = /T\d|\d:\d/.test(s);
        return new Date(hasZone || !hasTime ? s : s + 'Z');
    }
    function fmtDateTime(v, empty) {
        var d = parseUtc(v);
        if (!d || isNaN(d.getTime())) return empty === undefined ? '' : empty;
        return d.toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit', year: 'numeric' });
    }

    // Danh sách dài (giải của đơn vị, lịch sử đội...): chỉ hiện `step` mục đầu, nút "Xem thêm" mở tiếp từng đợt.
    // Dùng style.display chứ không dùng thuộc tính hidden vì CSS display:flex của thẻ con sẽ đè hidden.
    function limitList(listEl, step) {
        if (!listEl) return;
        step = step || 10;
        var items = Array.prototype.slice.call(listEl.children);
        if (items.length <= step) return;
        var shown = step;
        var wrap = document.createElement('div');
        wrap.className = 'btn-row justify-content-center mt-2';
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'btn btn-ghost btn-sm';
        wrap.appendChild(btn);
        listEl.insertAdjacentElement('afterend', wrap);
        function apply() {
            items.forEach(function (el, i) { el.style.display = i < shown ? '' : 'none'; });
            btn.textContent = 'Xem thêm (còn ' + (items.length - shown) + ')';
            wrap.style.display = shown >= items.length ? 'none' : '';
        }
        btn.addEventListener('click', function () { shown += step; apply(); });
        apply();
    }

    // Thanh số trang dùng chung: ‹ Trước 1 … 4 5 6 … 20 Sau ›. Nút mang data-page để trang tự bắt sự kiện.
    function pagerHtml(page, totalPages) {
        if (totalPages <= 1) return '';
        function btn(p, label, disabled, active) {
            return '<button type="button" class="btn ' + (active ? 'btn-primary' : 'btn-ghost') + ' btn-sm" data-page="' + p + '"' +
                (disabled ? ' disabled' : '') + (active ? ' aria-current="page"' : '') + '>' + label + '</button>';
        }
        var html = btn(page - 1, '‹ Trước', page <= 1, false);
        for (var p = 1; p <= totalPages; p++) {
            if (p === 1 || p === totalPages || Math.abs(p - page) <= 1) html += btn(p, String(p), false, p === page);
            else if (Math.abs(p - page) === 2) html += '<span class="hint px-1">…</span>';
        }
        html += btn(page + 1, 'Sau ›', page >= totalPages, false);
        return '<nav class="pager" aria-label="Phân trang">' + html + '</nav>';
    }

    // Danh sách dài phía trình duyệt: ô tìm kiếm + phân trang số. Dùng cho danh sách đã tải hết một lần
    // (giải của đơn vị, lịch sử đội, lịch sử trận...). opts: items, render(item) -> html, text(item) -> chuỗi để tìm,
    // pageSize (mặc định 10), placeholder, emptyText, listClass (mặc định feature-list),
    // wrap(rowsHtml) -> html (bảng: bọc <table>), after(bodyEl) gọi sau mỗi lần vẽ để gắn sự kiện,
    // state: đối tượng giữ trang số + từ khóa giữa các lần vẽ lại (vd tự cập nhật thời gian thực) — không truyền thì về trang 1.
    function listPager(root, opts) {
        if (!root) return;
        var items = opts.items || [];
        var size = opts.pageSize || 10;
        var state = opts.state || {};
        var page = state.page || 1, keyword = state.keyword || '';
        if (!items.length) { root.innerHTML = '<p class="muted-copy mt-3">' + escapeHtml(opts.emptyText || 'Chưa có dữ liệu.') + '</p>'; return; }
        var searchable = items.length > size && typeof opts.text === 'function';
        root.innerHTML = (searchable ? '<div class="list-search"><input type="search" class="input" maxlength="100" placeholder="' +
            escapeHtml(opts.placeholder || 'Tìm trong danh sách...') + '" aria-label="' + escapeHtml(opts.placeholder || 'Tìm trong danh sách') + '" /></div>' : '') +
            '<div class="' + (opts.listClass || 'feature-list') + ' mt-3" data-list-body></div><div data-list-pager></div>';
        var body = root.querySelector('[data-list-body]');
        var pager = root.querySelector('[data-list-pager]');
        // Bỏ dấu tiếng Việt để gõ "giai mua he" vẫn tìm ra "Giải mùa hè": tách dấu (NFD) rồi bỏ các ký tự dấu U+0300..U+036F.
        function norm(s) {
            var t = String(s || '').normalize('NFD'), out = '';
            for (var i = 0; i < t.length; i++) {
                var c = t.charCodeAt(i);
                if (c < 0x300 || c > 0x36f) out += t.charAt(i);
            }
            return out.replace(/đ/g, 'd').replace(/Đ/g, 'D').toLowerCase();
        }
        function draw() {
            var k = norm(keyword.trim());
            var list = k ? items.filter(function (it) { return norm(opts.text(it)).indexOf(k) >= 0; }) : items;
            var pages = Math.max(1, Math.ceil(list.length / size));
            if (page > pages) page = pages;
            state.page = page; state.keyword = keyword;
            var rows = list.slice((page - 1) * size, page * size).map(opts.render).join('');
            body.innerHTML = list.length ? (opts.wrap ? opts.wrap(rows) : rows)
                : '<p class="muted-copy">Không có mục nào khớp "' + escapeHtml(keyword.trim()) + '".</p>';
            pager.innerHTML = (list.length > size ? '<div class="hint mt-2">' + list.length + ' mục · trang ' + page + '/' + pages + '</div>' : '') + pagerHtml(page, pages);
            if (opts.after) opts.after(body);   // gắn lại sự kiện cho các nút trong trang vừa vẽ
        }
        pager.addEventListener('click', function (e) {
            var b = e.target.closest('[data-page]');
            if (!b || b.disabled) return;
            page = parseInt(b.dataset.page, 10); draw();
            root.scrollIntoView({ behavior: 'smooth', block: 'start' });
        });
        var input = root.querySelector('.list-search input');
        if (input) {
            input.value = input.defaultValue = keyword;   // vẽ lại giữ từ khóa (không tính là "đang gõ dở")
            input.addEventListener('input', function () { keyword = input.value; page = 1; draw(); });
        }
        draw();
    }

    // Như listPager nhưng cho bảng có sẵn trong HTML: vẽ dòng của trang hiện tại vào <tbody>, ô tìm đặt trước bảng,
    // thanh số trang đặt sau bảng. Gọi lại nhiều lần (đổi bộ lọc) thì dùng lại ô tìm/thanh trang cũ.
    // opts như listPager + cols (số cột cho dòng "không khớp"/rỗng).
    function tablePager(tbody, opts) {
        if (!tbody) return;
        var table = tbody.closest('table');
        // 14/12: nhận cả khung cuộn .i3-table-wrap (bảng xếp hạng…) — trước đây thanh số trang bị nhét vào trong khung cuộn của bảng
        var wrapEl = table && table.parentElement;
        var host = wrapEl && (wrapEl.classList.contains('table-wrap') || wrapEl.classList.contains('table-responsive') || wrapEl.classList.contains('i3-table-wrap')) ? wrapEl : table;
        var items = opts.items || [], size = opts.pageSize || 10, page = 1, keyword = '', cols = opts.cols || 1;
        var search = host.previousElementSibling && host.previousElementSibling.hasAttribute('data-table-search') ? host.previousElementSibling : null;
        var pager = host.nextElementSibling && host.nextElementSibling.hasAttribute('data-table-pager') ? host.nextElementSibling : null;
        if (!pager) { pager = document.createElement('div'); pager.setAttribute('data-table-pager', ''); host.insertAdjacentElement('afterend', pager); }
        var searchable = items.length > size && typeof opts.text === 'function';
        if (searchable && !search) {
            search = document.createElement('div');
            search.className = 'list-search mb-3'; search.setAttribute('data-table-search', '');
            search.innerHTML = '<input type="search" class="input" maxlength="100" placeholder="' + escapeHtml(opts.placeholder || 'Tìm trong bảng...') +
                '" aria-label="' + escapeHtml(opts.placeholder || 'Tìm trong bảng') + '" />';
            host.insertAdjacentElement('beforebegin', search);
        }
        if (search) { search.hidden = !searchable; search.querySelector('input').value = ''; }
        function norm(s) {
            var t = String(s || '').normalize('NFD'), out = '';
            for (var i = 0; i < t.length; i++) { var c = t.charCodeAt(i); if (c < 0x300 || c > 0x36f) out += t.charAt(i); }
            return out.replace(/đ/g, 'd').replace(/Đ/g, 'D').toLowerCase();
        }
        function draw() {
            var k = norm(keyword.trim());
            var list = k ? items.filter(function (it) { return norm(opts.text(it)).indexOf(k) >= 0; }) : items;
            var pages = Math.max(1, Math.ceil(list.length / size));
            if (page > pages) page = pages;
            tbody.innerHTML = list.length ? list.slice((page - 1) * size, page * size).map(opts.render).join('')
                : '<tr><td colspan="' + cols + '">' + escapeHtml(items.length ? 'Không có dòng nào khớp "' + keyword.trim() + '".' : (opts.emptyText || 'Chưa có dữ liệu.')) + '</td></tr>';
            pager.innerHTML = (list.length > size ? '<div class="hint mt-2">' + list.length + ' dòng · trang ' + page + '/' + pages + '</div>' : '') + pagerHtml(page, pages);
        }
        // Gắn sự kiện một lần cho mỗi bảng; lần gọi sau chỉ thay hàm vẽ.
        pager._draw = function (p) { page = p; draw(); host.scrollIntoView({ behavior: 'smooth', block: 'start' }); };
        if (!pager._wired) {
            pager._wired = true;
            pager.addEventListener('click', function (e) {
                var b = e.target.closest('[data-page]');
                if (b && !b.disabled) pager._draw(parseInt(b.dataset.page, 10));
            });
        }
        if (search) {
            search._input = function () { keyword = search.querySelector('input').value; page = 1; draw(); };
            if (!search._wired) { search._wired = true; search.querySelector('input').addEventListener('input', function () { search._input(); }); }
        }
        draw();
    }

    // Giá trị cho ô datetime-local theo giờ máy người dùng (yyyy-MM-ddTHH:mm).
    function localInputValue(d) {
        d = d || new Date();
        return new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
    }

    // Kiểm mốc thời gian NGAY KHI người dùng chọn/gõ (không đợi bấm Lưu).
    // ids: các ô datetime-local; rules(values) -> { id: 'thông báo lỗi' } với values[id] = Date | null.
    // Lịch chọn ngày không cho chọn giờ đã qua (min = bây giờ, cập nhật mỗi lần bấm vào ô).
    // opts.futureOnlyIfChanged: ô đã có giá trị cũ (trang Sửa) chỉ bị bắt "ở tương lai" khi người dùng đổi nó.
    // Trả về hàm check() -> true nếu không lỗi (dùng lại khi bấm Lưu).
    function liveTimeline(ids, rules, opts) {
        opts = opts || {};
        var inputs = ids.map(function (id) { return document.getElementById(id); }).filter(Boolean);
        var touched = {};
        function errorEl(input) {
            var next = input.nextElementSibling;
            if (next && next.classList.contains('live-time-error')) return next;
            var span = document.createElement('span');
            span.className = 'field-error live-time-error';
            span.setAttribute('aria-live', 'polite');
            input.insertAdjacentElement('afterend', span);
            return span;
        }
        function values() {
            var v = {};
            inputs.forEach(function (i) { var d = i.value ? new Date(i.value) : null; v[i.id] = d && !isNaN(d.getTime()) ? d : null; });
            return v;
        }
        function check(all) {
            var errs = rules(values()) || {};
            var ok = true;
            inputs.forEach(function (i) {
                var msg = errs[i.id] || '';
                if (msg) ok = false;
                var show = msg && (all || touched[i.id]);
                errorEl(i).textContent = show ? msg : '';
                i.classList.toggle('is-invalid', !!show);
                if (show) i.setAttribute('aria-invalid', 'true'); else i.removeAttribute('aria-invalid');
            });
            return ok;
        }
        inputs.forEach(function (i) {
            i.dataset.initial = i.value;
            var setMin = function () {
                if (opts.futureOnlyIfChanged && i.dataset.initial && i.value === i.dataset.initial && new Date(i.value) < new Date()) return;
                i.min = localInputValue(new Date());
            };
            setMin();
            i.addEventListener('focus', setMin);
            ['input', 'change', 'blur'].forEach(function (ev) {
                i.addEventListener(ev, function () { if (i.value || ev !== 'blur') touched[i.id] = true; check(false); });
            });
        });
        return {
            check: function () { return check(true); },
            // Trang Sửa: nạp giá trị cũ xong thì ghi nhớ lại làm mốc "chưa đổi".
            reset: function () { touched = {}; inputs.forEach(function (i) { i.dataset.initial = i.value; }); check(false); },
            changed: function (id) { var i = document.getElementById(id); return !!i && i.value !== i.dataset.initial; }
        };
    }

    // Thanh lọc dùng chung cho cả dự án: lọc NGAY khi đổi — ô chọn / ngày / hộp kiểm áp dụng liền, ô gõ chữ áp dụng
    // sau khi ngừng gõ ~0,4 giây; Enter cũng áp dụng ngay. Không cần nút "Lọc". apply() do từng trang tự viết.
    function autoFilter(form, apply, opts) {
        if (!form) return;
        var delay = (opts && opts.delay) || 400, timer = null;
        var run = function () { clearTimeout(timer); timer = null; apply(); };
        form.addEventListener('submit', function (e) { e.preventDefault(); run(); });
        form.addEventListener('input', function (e) {
            var t = e.target;
            if (!t || !t.matches('input[type=search], input[type=text], input[type=number], input:not([type])')) return;
            clearTimeout(timer);
            timer = setTimeout(run, delay);
        });
        form.addEventListener('change', function (e) {
            var t = e.target;
            if (!t || t.matches('input[type=search], input[type=text], input[type=number], input:not([type])')) return;
            run();
        });
    }

    // Nút con mắt hiện / ẩn mật khẩu cho MỌI ô mật khẩu (góp ý 28/11: đổi mật khẩu, đăng ký, đặt lại mật khẩu trước đây
    // không xem lại được mình đã gõ gì). Trang đăng nhập đã có nút riêng (#toggle-password) nên bỏ qua ô đã có nút.
    var EYE_OPEN = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"></path><circle cx="12" cy="12" r="3"></circle></svg>';
    var EYE_OFF = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94"></path><path d="M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19"></path><path d="M14.12 14.12a3 3 0 1 1-4.24-4.24"></path><line x1="1" y1="1" x2="23" y2="23"></line></svg>';
    function addPasswordToggles(root) {
        (root || document).querySelectorAll('input[type=password]:not([data-pw-eye])').forEach(function (input) {
            input.setAttribute('data-pw-eye', '1');
            if (input.parentElement && input.parentElement.querySelector('.login-eye, .pw-eye')) return;
            var host = input.parentElement;
            // Khung có sẵn của các trang tài khoản (đã position: relative): gắn nút vào luôn, thay biểu tượng ổ khóa trang trí.
            var inBox = host && host.matches('.login-input-box, .reg-box');
            if (inBox) {
                var lock = host.querySelector('.reg-icon');
                if (lock) lock.remove();
            } else {
                host = document.createElement('span');
                host.className = 'pw-wrap';
                input.parentNode.insertBefore(host, input);
                host.appendChild(input);
            }
            var btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'pw-eye';
            btn.setAttribute('aria-label', 'Hiện mật khẩu');
            btn.title = 'Hiện mật khẩu';
            btn.innerHTML = EYE_OPEN;
            btn.addEventListener('click', function () {
                var show = input.type === 'password';
                input.type = show ? 'text' : 'password';
                btn.innerHTML = show ? EYE_OFF : EYE_OPEN;
                btn.setAttribute('aria-label', show ? 'Ẩn mật khẩu' : 'Hiện mật khẩu');
                btn.title = show ? 'Ẩn mật khẩu' : 'Hiện mật khẩu';
                input.focus();
            });
            input.classList.add('has-eye');
            host.appendChild(btn);
        });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', function () { addPasswordToggles(); });
    else addPasswordToggles();

    // Kiểm email người cần mời vào đơn vị NGAY khi đang gõ (góp ý 28/11): sai email, không phải Ban tổ chức, đã thuộc đơn vị
    // khác… thì báo luôn dưới ô, và đánh dấu ô (data-invitee-bad) để form chặn gửi. getOrgId: hàm trả mã đơn vị (hoặc null
    // khi đang lập đơn vị mới).
    // UC-42 — bấm vào nhà tài trợ ở bất kỳ trang công khai nào: mở hộp chi tiết (logo, hạng cao nhất, website,
    // các giải nhà tài trợ đồng hành). Gắn bằng thuộc tính data-sponsor="Tên nhà tài trợ" trên thẻ bất kỳ.
    var sponsorBox = null;
    function sponsorDetail(name) {
        var esc = escapeHtml;
        if (!sponsorBox) {
            sponsorBox = document.createElement('div');
            sponsorBox.className = 'modal-overlay sponsor-modal';
            sponsorBox.setAttribute('role', 'dialog');
            sponsorBox.setAttribute('aria-modal', 'true');
            sponsorBox.innerHTML = '<div class="modal-box"><div class="sp-body"></div>' +
                '<div class="modal-actions"><button type="button" class="btn btn-ghost" data-close>Đóng</button></div></div>';
            document.body.appendChild(sponsorBox);
            var close = function () { sponsorBox.classList.remove('show'); };
            sponsorBox.addEventListener('click', function (e) { if (e.target === sponsorBox || e.target.closest('[data-close]')) close(); });
            document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && sponsorBox.classList.contains('show')) close(); });
        }
        var body = sponsorBox.querySelector('.sp-body');
        body.innerHTML = '<div class="text-muted py-3">Đang tải thông tin nhà tài trợ…</div>';
        sponsorBox.classList.add('show');
        sponsorBox.querySelector('[data-close]').focus();
        Api.get('/api/sponsors/profile?name=' + encodeURIComponent(name)).then(function (res) {
            var s = (res && res.data) || {};
            var logo = safeUrl(s.logoUrl), site = safeUrl(s.websiteUrl);
            var head = '<div class="sp-head">' +
                (logo ? '<img class="sp-logo" src="' + esc(logo) + '" alt="Logo ' + esc(s.name) + '">'
                      : '<span class="sp-logo sponsor-initial">' + esc((s.name || '?').trim().charAt(0).toUpperCase()) + '</span>') +
                '<div class="min-w-0"><div class="modal-title mb-1">' + esc(s.name) + '</div>' +
                '<span class="badge badge-gold">Hạng ' + esc(s.topTierLabel) + '</span> ' +
                '<span class="text-muted small">Đồng hành cùng ' + Number(s.tournamentCount || 0) + ' giải</span></div></div>';
            var list = (s.tournaments || []).map(function (t) {
                return '<a class="sp-tour" href="/bracket/view.html?id=' + Number(t.tournamentId) + '">' +
                    '<span class="min-w-0"><span class="sp-tour-name">' + esc(t.tournamentName) + '</span>' +
                    '<span class="sp-tour-sub">' + esc(t.gameName) + ' · ' + esc(fmtDateTime(t.startAt)) + '</span></span>' +
                    '<span class="sp-tour-side"><span class="badge ' + esc(t.statusClass || '') + '">' + esc(t.status) + '</span>' +
                    '<span class="sp-tour-tier">Hạng ' + esc(t.tierLabel) + '</span></span></a>';
            }).join('');
            body.innerHTML = head + '<div class="sp-sec">Các giải được tài trợ</div><div class="sp-tours">' + list + '</div>' +
                (site ? '<a class="btn btn-primary w-100 mt-3" href="' + esc(site) + '" target="_blank" rel="noopener noreferrer sponsored">Truy cập website nhà tài trợ ↗</a>'
                      : '<div class="text-muted small mt-3">Nhà tài trợ chưa cung cấp website.</div>');
        }).catch(function (err) {
            body.innerHTML = '<div class="text-muted py-3">' + esc((err && err.message) || 'Không tải được thông tin nhà tài trợ.') + '</div>';
        });
    }
    document.addEventListener('click', function (e) {
        var el = e.target.closest && e.target.closest('[data-sponsor]');
        if (!el || e.ctrlKey || e.metaKey || e.shiftKey) return;
        e.preventDefault();
        sponsorDetail(el.getAttribute('data-sponsor'));
    });

    function inviteeCheck(input, getOrgId) {
        if (!input || input.dataset.inviteeCheck) return;
        input.dataset.inviteeCheck = '1';
        var hint = document.createElement('span');
        hint.className = 'invitee-check';
        hint.setAttribute('aria-live', 'polite');
        // Form một hàng (.inline-form: ô email + vai trò + nút): dòng báo nằm riêng một hàng dưới cả form, không làm cột
        // email cao lên đẩy lệch ô bên cạnh và nút (góp ý 28/11).
        var inline = input.form && input.form.classList.contains('inline-form');
        if (inline) { hint.classList.add('inline-full'); input.form.appendChild(hint); }
        else input.insertAdjacentElement('afterend', hint);
        var timer = null, seq = 0, last = null;
        function run() {
            var v = input.value.trim();
            if (v === last) return;
            last = v;
            var my = ++seq;
            input.removeAttribute('data-invitee-bad');
            if (!v || !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(v)) { hint.textContent = ''; hint.className = 'invitee-check'; return; }
            hint.textContent = 'Đang kiểm tra…';
            hint.className = 'invitee-check';
            var org = getOrgId ? getOrgId() : null;
            Api.post('/api/organizations/invitee-check', { Email: v, OrganizationId: org || null }).then(function (res) {
                if (my !== seq) return;
                var d = (res && res.data) || res || {};
                hint.textContent = d.message || '';
                hint.className = 'invitee-check ' + (d.ok ? 'ok' : 'bad');
                if (!d.ok) input.setAttribute('data-invitee-bad', d.message || 'Email này không mời được.');
            }).catch(function () { if (my === seq) { hint.textContent = ''; hint.className = 'invitee-check'; last = null; } });
        }
        input.addEventListener('input', function () { clearTimeout(timer); timer = setTimeout(run, 500); });
        input.addEventListener('blur', function () { clearTimeout(timer); run(); });
        input.form && input.form.addEventListener('reset', function () { last = null; hint.textContent = ''; hint.className = 'invitee-check'; input.removeAttribute('data-invitee-bad'); });
    }

    return {
        addPasswordToggles: addPasswordToggles, inviteeCheck: inviteeCheck, sponsorDetail: sponsorDetail,
        localInputValue: localInputValue, liveTimeline: liveTimeline, autoFilter: autoFilter,
        parseUtc: parseUtc, fmtDateTime: fmtDateTime, limitList: limitList, pagerHtml: pagerHtml, listPager: listPager, tablePager: tablePager,
        escapeHtml: escapeHtml, safeUrl: safeUrl, avatarInner: avatarInner, showAlert: showAlert, clearAlert: clearAlert, clearFieldErrors: clearFieldErrors,
        applyFieldErrors: applyFieldErrors, qs: qs, qsInt: qsInt, requireAuth: requireAuth, currentUser: currentUser,
        setFlash: setFlash, consumeFlash: consumeFlash
    };
})();
