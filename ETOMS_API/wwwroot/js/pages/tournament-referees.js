// Trang Gán trọng tài (luồng chính 4, TOUR-13): BTC chọn một trọng tài rồi gán cho từng trận hoặc cả vòng.
// Bố cục: [lý do chưa gán được] [khung chọn trọng tài + gán cả vòng] [danh sách trận có tìm kiếm, phân trang].
// Khung chọn chỉ dựng MỘT lần: gán xong hay tự cập nhật thì chỉ vẽ lại danh sách trận, người đang chọn vẫn giữ
// (trước 23/12 mỗi lần gán đều vẽ lại cả trang — mất người đang chọn, về trang 1 — gán 10 trận phải chọn lại 10 lần).
(function () {
    var tournamentId = null;
    var selected = null;     // trọng tài đang chọn: { accountId, fullName, email }
    var searchTimer = null;
    var pagerState = {};     // trang số + từ khóa của danh sách trận, giữ qua các lần vẽ lại

    function base() { return '/api/tournaments/' + tournamentId; }
    function el(id) { return document.getElementById(id); }
    function flash() { return el('flash'); }

    function showEmpty(title, message) {
        el('referee-root').innerHTML = '<div class="card-etoms"><div class="empty"><h3>' + Ui.escapeHtml(title) + '</h3>' +
            '<p>' + Ui.escapeHtml(message) + '</p></div></div>';
    }

    // ===== Vẽ =====

    function layoutHtml() {
        return '<div id="ref-blocked"></div><div id="ref-picker"></div><div id="ref-matches"></div>' +
            '<div class="btn-row mt-4"><a class="btn btn-ghost" href="/tournament/dashboard.html?id=' + tournamentId + '">Bảng điều hành</a></div>';
    }

    function pickerHtml() {
        return '<div class="card-etoms mb-3"><div class="body">' +
            '<div class="field"><label for="referee-search">Chọn trọng tài</label>' +
            '<input id="referee-search" maxlength="100" class="input" autocomplete="off" placeholder="Nhập tên hoặc email, ít nhất 2 ký tự" />' +
            '<div class="hint" id="selected-referee">Chưa chọn trọng tài.</div>' +
            '<div id="candidate-list" style="margin-top:10px"></div></div>' +
            '<div class="field mb-0" id="round-field"><label for="round-select">Gán cả vòng</label>' +
            '<div class="d-flex flex-wrap gap-2"><select id="round-select" class="select filter-select"></select>' +
            '<button type="button" class="btn btn-ghost" id="assign-round">Gán cho cả vòng</button></div></div>' +
            '</div></div>';
    }

    // Danh sách vòng có thể đổi (vd sinh thêm vòng knockout) — giữ vòng đang chọn nếu vẫn còn.
    function renderRounds(rounds) {
        var select = el('round-select');
        var current = select.value;
        select.innerHTML = rounds.map(function (r) {
            return '<option value="' + r.stageNo + ':' + r.roundNo + '">' + Ui.escapeHtml(r.label) + '</option>';
        }).join('');
        if (rounds.some(function (r) { return r.stageNo + ':' + r.roundNo === current; })) select.value = current;
        // Không tính là "đang chọn dở" (layout.js chờ người dùng điền xong mới tự vẽ lại).
        Array.prototype.forEach.call(select.options, function (o) { o.defaultSelected = o.selected; });
        el('round-field').hidden = rounds.length === 0;
    }

    function matchRow(m) {
        var referee = m.refereeName ? 'Trọng tài: ' + m.refereeName : 'Chưa có trọng tài, Ban tổ chức phân xử';
        var actions = m.canAssign
            ? '<button type="button" class="btn btn-primary" data-assign="' + m.matchId + '">Gán</button>' +
              (m.refereeAccountId ? '<button type="button" class="btn btn-ghost" data-clear="' + m.matchId + '">Bỏ</button>' : '')
            : '';
        return '<div class="member-card" style="justify-content:space-between;flex-wrap:wrap;gap:10px;margin-bottom:10px">' +
            '<div class="grow"><div class="nm">' + Ui.escapeHtml(m.teamAName + ' vs ' + m.teamBName) + '</div>' +
            '<div class="rl">' + Ui.escapeHtml(m.roundLabel + ' · ' + (m.scheduledAt ? Ui.fmtDateTime(m.scheduledAt) : 'Chưa xếp lịch')) + '</div>' +
            '<div class="rl">' + Ui.escapeHtml(referee) + '</div></div>' +
            '<span class="badge ' + Ui.escapeHtml(m.statusClass) + '">' + Ui.escapeHtml(m.statusLabel) + '</span>' +
            '<div class="d-flex gap-2">' + actions +
            '<a class="btn btn-ghost" href="/match/detail.html?id=' + m.matchId + '">Mở trận</a>' +
            '<a class="btn btn-ghost" href="/match/pick-ban.html?id=' + m.matchId + '">Cấm chọn bản đồ</a></div></div>';
    }

    function render(board) {
        el('page-title').textContent = 'Gán trọng tài ' + board.tournamentName;
        if (!el('ref-matches')) el('referee-root').innerHTML = layoutHtml();

        el('ref-blocked').innerHTML = board.blockedReason ? '<div class="pending-banner">' + Ui.escapeHtml(board.blockedReason) + '</div>' : '';

        var picker = el('ref-picker');
        if (board.canAssign && !el('referee-search')) { picker.innerHTML = pickerHtml(); wirePicker(); }
        if (!board.canAssign) { picker.innerHTML = ''; selected = null; }
        if (board.canAssign) renderRounds(board.rounds);

        var list = el('ref-matches');
        if (!board.matches.length) {
            list.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Giải chưa có trận đấu</h3><p>Trận đấu được tạo khi sinh nhánh đấu.</p></div></div>';
            return;
        }
        // Giải nhiều trận: tìm theo đội/vòng/trọng tài + phân trang 10 trận (góp ý 27/11).
        Ui.listPager(list, {
            items: board.matches, pageSize: 10, listClass: 'ref-match-list', render: matchRow, state: pagerState,
            placeholder: 'Tìm trận theo đội, vòng, trọng tài...',
            text: function (m) { return m.teamAName + ' ' + m.teamBName + ' ' + m.roundLabel + ' ' + (m.refereeName || 'chưa có trọng tài') + ' ' + m.statusLabel; }
        });
    }

    // ===== Chọn trọng tài =====

    function selectReferee(candidate) {
        selected = candidate;
        el('selected-referee').textContent = 'Đang chọn: ' + candidate.fullName + ' (' + candidate.email + ')';
        el('candidate-list').innerHTML = '';
    }

    function renderCandidates(candidates, q) {
        var box = el('candidate-list');
        if (!candidates.length) {
            box.innerHTML = q
                ? '<div class="hint">Không tìm thấy trọng tài phù hợp.</div>'
                : '<div class="hint">Đơn vị đứng tên giải chưa có thành viên vai trò Trọng tài. Chủ nhiệm đơn vị mời tài khoản Ban tổ chức vào đơn vị rồi đổi vai trò thành "Trọng tài" ở trang Quản lý đơn vị.</div>';
            return;
        }
        box.innerHTML = '';
        candidates.forEach(function (c) {
            var btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'btn btn-ghost';
            btn.style.margin = '0 8px 8px 0';
            btn.textContent = c.fullName + ' · ' + c.email;
            btn.addEventListener('click', function () { selectReferee(c); });
            box.appendChild(btn);
        });
    }

    // Giải đứng tên đơn vị: danh sách = các Trọng tài của đơn vị (hiện ngay, gõ để lọc).
    async function loadCandidates(q) {
        try {
            renderCandidates(await Api.get(base() + '/referee-candidates?q=' + encodeURIComponent(q || '')), q);
        } catch (err) {
            Ui.showAlert(flash(), 'danger', err.message);
        }
    }

    function wirePicker() {
        var input = el('referee-search');
        input.addEventListener('input', function () {
            clearTimeout(searchTimer);
            var q = input.value.trim();
            searchTimer = setTimeout(function () { loadCandidates(q); }, 250);
        });
        el('assign-round').addEventListener('click', assignRound);
        loadCandidates('');
    }

    function requireSelected() {
        if (selected) return true;
        Ui.showAlert(flash(), 'danger', 'Vui lòng chọn trọng tài trước.');
        return false;
    }

    // ===== Gán / bỏ =====

    // Gọi API ghi, tải lại bảng; trả kết quả (lỗi thì báo và trả null).
    async function run(action) {
        Ui.clearAlert(flash());
        try {
            var res = await action();
            await load();
            return res;
        } catch (err) {
            Ui.showAlert(flash(), 'danger', err.message);
            return null;
        }
    }

    async function assignRound() {
        if (!requireSelected()) return;
        var parts = el('round-select').value.split(':');
        var res = await run(function () {
            return Api.post(base() + '/referee-board/round', {
                stageNo: parseInt(parts[0], 10), roundNo: parseInt(parts[1], 10), refereeAccountId: selected.accountId
            });
        });
        if (!res) return;
        var skipped = res.data.skippedMatches;
        Ui.showAlert(flash(), skipped.length ? 'danger' : 'success', res.message + (skipped.length ? ' ' + skipped.join(' ') : ''));
    }

    async function assignMatch(matchId) {
        if (!requireSelected()) return;
        var refereeId = selected.accountId;
        var res = await run(function () { return Api.put(base() + '/matches/' + matchId + '/referee', { refereeAccountId: refereeId }); });
        if (res) Ui.showAlert(flash(), 'success', res.message);
    }

    async function clearMatch(matchId) {
        if (!await window.etomsConfirm('Bỏ trọng tài của trận này? Quyền phân xử sẽ thuộc Ban tổ chức.')) return;
        var res = await run(function () { return Api.put(base() + '/matches/' + matchId + '/referee', { refereeAccountId: null }); });
        if (res) Ui.showAlert(flash(), 'success', res.message);
    }

    // Nút Gán / Bỏ của mọi trận: một bộ nghe trên khung trang (danh sách vẽ lại bao nhiêu lần cũng không phải gắn lại).
    function onRootClick(e) {
        var assign = e.target.closest('[data-assign]');
        if (assign) { assignMatch(assign.dataset.assign); return; }
        var clear = e.target.closest('[data-clear]');
        if (clear) clearMatch(clear.dataset.clear);
    }

    async function load() {
        try {
            render(await Api.get(base() + '/referee-board'));
        } catch (err) {
            if (err.status === 404) showEmpty('Không tìm thấy giải đấu', 'Giải không tồn tại.');
            else if (err.status === 403) showEmpty('Bạn không thể gán trọng tài cho giải này', 'Chỉ Ban tổ chức của giải được gán trọng tài.');
            else showEmpty('Không tải được danh sách trận', err.message);
        }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        var me = await Ui.requireAuth();
        if (!me) return;

        tournamentId = Ui.qsInt('id');
        if (tournamentId === null) {
            showEmpty('Không xác định được giải đấu', 'Đường dẫn thiếu mã giải.');
            return;
        }
        el('referee-root').addEventListener('click', onRootClick);
        await load();
        // Thời gian thực: xếp lịch, sinh / khóa nhánh, trận có kết quả… ở nơi khác thì danh sách tự cập nhật
        // (chủ đề 'tournament:<id>' lấy từ địa chỉ trang). Đang gõ tìm trọng tài / tìm trận thì chờ gõ xong.
        if (window.EtomsLive) EtomsLive.watch(null, load, { guard: '#referee-root' });
    });
})();
