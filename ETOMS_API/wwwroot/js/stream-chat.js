// Bình luận + tặng quà khi xem livestream (UC-46, góp ý 04/12) — dùng chung kết nối thời gian thực của layout.js (EtomsLive).
// Máy chủ: Hubs/NotificationHub.cs (JoinStream / SendStreamChat / SendStreamGift / DeleteStreamChat) + Hubs/StreamChat.cs.
// Quà là hiệu ứng ảo miễn phí, không mua bán, không số dư (LI-02).
//   var chat = StreamChat.mount(khungChứa, livestreamId, { stage: phầnTửVideo });   chat.destroy() khi đổi kênh.
window.StreamChat = (function () {
    var esc = function (s) { return Ui.escapeHtml(s == null ? '' : String(s)); };
    var current = null;   // chỉ một khung đang mở mỗi trang
    var wired = false;

    // Câu báo cho người dùng: máy chủ trả { ok: false, message } khi từ chối (gửi nhanh quá...); lỗi kết nối của SignalR
    // (tiếng Anh, vd "Server timeout elapsed...") đổi sang câu tiếng Việt — không bao giờ hiện lỗi kỹ thuật.
    function serverMessage(err) {
        var m = (err && err.message) || '';
        var i = m.indexOf('HubException:');
        if (i >= 0) return m.slice(i + 13).trim();
        if (err && err.soft) return m;
        if (/[^\u0000-\u007F]/.test(m)) return m;   // câu tiếng Việt sẵn (vd EtomsLive.invoke chờ kết nối quá lâu)
        if (/timeout|disconnect|connection|canceled|cancelled|closed/i.test(m)) return 'Mất kết nối tới máy chủ, đang kết nối lại — bạn thử lại sau vài giây nhé.';
        return 'Không gửi được, vui lòng thử lại.';
    }
    // Gọi hàm của hub; kết quả { ok: false } coi như lỗi mềm (chỉ hiện câu báo).
    async function call() {
        var res = await EtomsLive.invoke.apply(null, arguments);
        if (res && res.ok === false) { var e = new Error(res.message || 'Không gửi được, vui lòng thử lại.'); e.soft = true; throw e; }
        return res;
    }
    function timeText(at) {
        var d = Ui.parseUtc(at);
        return d ? d.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' }) : '';
    }

    function wireOnce() {
        if (wired || !window.EtomsLive) return;
        wired = true;
        EtomsLive.on('streamChat', function (m) { if (current) current.add(m, true); });
        EtomsLive.on('streamChatRemoved', function (x) { if (current) current.remove(x && x.id); });
        EtomsLive.onConnected(function () { if (current) current.join(); });
    }

    function mount(root, livestreamId, opts) {
        opts = opts || {};
        if (current) current.destroy();
        wireOnce();
        root.innerHTML =
            '<section class="card-etoms stream-chat">' +
            '<div class="sc-head"><div class="section-title m-0">Bình luận trực tiếp</div>' +
            '<span class="sc-gifts-count" title="Số quà người xem đã tặng trong buổi phát">🎁 <b>0</b> quà</span></div>' +
            '<div class="sc-list" aria-live="polite"><div class="sc-empty">Đang kết nối…</div></div>' +
            '<button type="button" class="sc-new" hidden>Có bình luận mới ↓</button>' +
            '<div class="sc-foot"></div></section>';
        var list = root.querySelector('.sc-list'), foot = root.querySelector('.sc-foot'), newBtn = root.querySelector('.sc-new');
        var countEl = root.querySelector('.sc-gifts-count b');
        var state = { canModerate: false, ids: {}, chatGap: 2000, giftGap: 3000 };

        function nearBottom() { return list.scrollHeight - list.scrollTop - list.clientHeight < 60; }
        function toBottom() { list.scrollTop = list.scrollHeight; newBtn.hidden = true; }
        newBtn.addEventListener('click', toBottom);
        list.addEventListener('scroll', function () { if (nearBottom()) newBtn.hidden = true; });

        function rowHtml(m) {
            var del = state.canModerate && m.kind === 'chat'
                ? '<button type="button" class="sc-del" data-del="' + Number(m.id) + '" title="Gỡ bình luận" aria-label="Gỡ bình luận">×</button>' : '';
            if (m.kind === 'gift')
                return '<div class="sc-row sc-gift" data-id="' + Number(m.id) + '"><span class="sc-gift-icon">' + esc(m.giftIcon) + '</span>' +
                    '<span class="min-w-0"><b>' + esc(m.name) + '</b> ' + esc(m.body) + '</span><span class="sc-time">' + esc(timeText(m.at)) + '</span></div>';
            return '<div class="sc-row" data-id="' + Number(m.id) + '"><span class="sc-avatar">' + Ui.avatarInner(m.avatarUrl, m.name) + '</span>' +
                '<span class="min-w-0 flex-grow-1"><span class="sc-name">' + esc(m.name) + '</span><span class="sc-time">' + esc(timeText(m.at)) + '</span>' +
                '<span class="sc-body">' + esc(m.body) + '</span></span>' + del + '</div>';
        }

        function burst(icon) {
            var stage = opts.stage && opts.stage();
            if (!stage) return;
            for (var i = 0; i < 6; i++) {
                var f = document.createElement('span');
                f.className = 'sc-float';
                f.textContent = icon;
                f.style.left = (10 + Math.random() * 80) + '%';
                f.style.animationDelay = (i * 0.12) + 's';
                stage.appendChild(f);
                setTimeout(function (el) { el.remove(); }.bind(null, f), 2600);
            }
        }

        function footHtml(info) {
            if (!info.open) return '<div class="sc-closed">Khung bình luận mở khi livestream <b>đang phát</b>.</div>';
            if (!info.canSend) {
                if (window.Auth && Auth.getAccessToken && Auth.getAccessToken())
                    return '<div class="sc-closed">Tài khoản của bạn hiện không được phép bình luận.</div>';
                return '<div class="sc-closed"><a href="/auth/login.html?returnUrl=' + encodeURIComponent(location.pathname + location.search) +
                    '">Đăng nhập</a> để bình luận và tặng quà.</div>';
            }
            return '<div class="sc-giftbar" role="group" aria-label="Tặng quà (miễn phí)">' + info.gifts.map(function (g) {
                return '<button type="button" class="sc-giftbtn" data-gift="' + esc(g.code) + '" title="' + esc(g.label) + ' (miễn phí)">' + esc(g.icon) + '</button>';
            }).join('') + '</div>' +
                '<form class="sc-form" autocomplete="off"><input class="input" name="body" maxlength="' + Number(info.maxLength || 200) +
                '" placeholder="Viết bình luận…" aria-label="Nội dung bình luận" />' +
                '<button class="btn btn-primary btn-sm" type="submit">Gửi</button></form><div class="sc-err" aria-live="polite"></div>';
        }

        function showErr(msg) {
            var e = foot.querySelector('.sc-err');
            if (!e) return;
            e.textContent = msg || '';
            clearTimeout(showErr.t);
            if (msg) showErr.t = setTimeout(function () { e.textContent = ''; }, 4000);
        }

        foot.addEventListener('submit', async function (e) {
            e.preventDefault();
            var input = foot.querySelector('input[name=body]');
            var text = input.value.trim();
            if (!text) return;
            var btn = foot.querySelector('.sc-form button');
            if (btn.disabled) return;
            btn.disabled = true;
            var wait = 0;
            try { await call('SendStreamChat', livestreamId, text); input.value = ''; showErr(''); wait = state.chatGap; }
            catch (err) { showErr(serverMessage(err)); }
            finally { setTimeout(function () { btn.disabled = false; }, wait); input.focus(); }
        });
        foot.addEventListener('click', async function (e) {
            var g = e.target.closest('[data-gift]');
            if (!g || g.disabled) return;
            // Khóa cả hàng quà đúng bằng khoảng chờ của máy chủ (3 giây) — bấm liên tục không gửi thêm, không báo lỗi.
            var bar = foot.querySelectorAll('[data-gift]');
            bar.forEach(function (b) { b.disabled = true; });
            var giftBar = foot.querySelector('.sc-giftbar');
            if (giftBar) giftBar.classList.add('cooling');
            var wait = 1000;
            try { await call('SendStreamGift', livestreamId, g.dataset.gift); showErr(''); wait = state.giftGap; }
            catch (err) { showErr(serverMessage(err)); }
            finally {
                setTimeout(function () {
                    foot.querySelectorAll('[data-gift]').forEach(function (b) { b.disabled = false; });
                    var gb = foot.querySelector('.sc-giftbar'); if (gb) gb.classList.remove('cooling');
                }, wait);
            }
        });
        list.addEventListener('click', async function (e) {
            var d = e.target.closest('[data-del]');
            if (!d) return;
            if (!(await window.etomsConfirm('Gỡ bình luận này khỏi khung bình luận?', { title: 'Gỡ bình luận', okText: 'Gỡ' }))) return;
            try { await call('DeleteStreamChat', livestreamId, Number(d.dataset.del)); }
            catch (err) { window.etomsAlert(serverMessage(err), { title: 'Không gỡ được' }); }
        });

        var api = {
            id: livestreamId,
            join: async function () {
                try {
                    var info = await call('JoinStream', livestreamId);
                    if (current !== api) return;
                    state.chatGap = info.chatGapMs || 2000;
                    state.giftGap = info.giftGapMs || 3000;
                    state.canModerate = !!info.canModerate;
                    state.ids = {};
                    countEl.textContent = info.giftCount || 0;
                    var msgs = info.messages || [];
                    msgs.forEach(function (m) { state.ids[m.id] = 1; });
                    list.innerHTML = msgs.length ? msgs.map(rowHtml).join('')
                        : '<div class="sc-empty">' + (info.open ? 'Chưa có bình luận. Hãy là người đầu tiên!' : 'Chưa có bình luận.') + '</div>';
                    // Giữ nội dung đang gõ khi kết nối lại.
                    var typed = foot.querySelector('input[name=body]');
                    var keep = typed ? typed.value : '';
                    foot.innerHTML = footHtml(info);
                    if (keep && foot.querySelector('input[name=body]')) foot.querySelector('input[name=body]').value = keep;
                    toBottom();
                } catch (err) {
                    if (current !== api) return;
                    list.innerHTML = '<div class="sc-empty">' + esc(serverMessage(err)) + '</div>';
                    foot.innerHTML = '';
                }
            },
            add: function (m, live) {
                if (!m || m.livestreamId != null && m.livestreamId !== livestreamId) return;
                if (state.ids[m.id]) return;
                state.ids[m.id] = 1;
                var stick = nearBottom();
                var empty = list.querySelector('.sc-empty');
                if (empty) empty.remove();
                list.insertAdjacentHTML('beforeend', rowHtml(m));
                while (list.children.length > 80) list.firstElementChild.remove();
                if (m.kind === 'gift') { countEl.textContent = Number(countEl.textContent || 0) + 1; if (live) burst(m.giftIcon); }
                if (stick) toBottom(); else newBtn.hidden = false;
            },
            remove: function (id) {
                var row = list.querySelector('.sc-row[data-id="' + Number(id) + '"]');
                if (row) row.remove();
            },
            destroy: function () {
                if (current === api) current = null;
                try { EtomsLive.invoke('LeaveStream', livestreamId).catch(function () { }); } catch (e) { }
                root.innerHTML = '';
            }
        };
        current = api;
        api.join();
        return api;
    }

    return { mount: mount };
})();
