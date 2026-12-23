// Trang Xếp lịch (luồng chính 4): mỗi vòng một khung — xếp giờ từng trận hoặc cả vòng (giờ trận đầu + khoảng cách).
// Mỗi lần lưu / tự cập nhật đều vẽ lại toàn bộ, nhưng trang số + từ khóa tìm của từng vòng được giữ (pagerStates).
(function () {
    var tournamentId = null;
    var pagerStates = {};   // 'stageNo-roundNo' → { page, keyword } của danh sách trận vòng đó

    function flash() { return document.getElementById('flash'); }

    function showEmpty(title, message) {
        document.getElementById('schedule-root').innerHTML =
            '<div class="card-etoms"><div class="empty"><h3>' + Ui.escapeHtml(title) + '</h3>' +
            '<p>' + Ui.escapeHtml(message) + '</p></div></div>';
    }

    // Server trả giờ UTC không kèm Z.
    function fromServer(value) {
        return value ? new Date(/Z$/.test(value) ? value : value + 'Z') : null;
    }

    function formatTime(value) {
        var date = fromServer(value);
        return date ? date.toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit', year: 'numeric' }) : '';
    }

    function toLocalInput(date) {
        var pad = function (n) { return String(n).padStart(2, '0'); };
        return date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate()) +
            'T' + pad(date.getHours()) + ':' + pad(date.getMinutes());
    }

    // Ô datetime-local trả giờ máy người dùng; gửi lên server dạng UTC.
    function toUtc(value) {
        return value ? new Date(value).toISOString() : null;
    }

    function openPicker(input) {
        try { input.showPicker(); } catch (e) { /* trình duyệt cũ vẫn dùng được biểu tượng lịch */ }
    }

    function timeInput(attrs, value, min) {
        return '<input type="datetime-local" class="input" style="max-width:230px" ' + attrs +
            ' value="' + Ui.escapeHtml(value || '') + '" min="' + Ui.escapeHtml(min) + '" />';
    }

    function matchRow(m, min) {
        var when = m.scheduledAt
            ? '<div class="rl"><strong>' + Ui.escapeHtml(formatTime(m.scheduledAt)) + '</strong> · Điểm danh mở lúc ' + Ui.escapeHtml(formatTime(m.checkInOpenAt)) + '</div>'
            : '<div class="rl">Chưa xếp giờ</div>';
        var referee = '<div class="rl">' + Ui.escapeHtml(m.refereeName ? 'Trọng tài: ' + m.refereeName : 'Chưa có trọng tài, Ban tổ chức phân xử') + '</div>';
        var editor = m.canEdit
            ? '<div class="d-flex flex-wrap align-items-center gap-2">' +
                timeInput('data-time="' + m.matchId + '" aria-label="Giờ thi đấu ' + Ui.escapeHtml(m.label) + '"', m.scheduledAt ? toLocalInput(fromServer(m.scheduledAt)) : '', min) +
                '<button type="button" class="btn btn-primary" data-save="' + m.matchId + '">Lưu giờ</button>' +
                (m.scheduledAt ? '<button type="button" class="btn btn-ghost" data-clear="' + m.matchId + '">Bỏ giờ</button>' : '') +
              '</div>'
            : '<div class="hint">' + Ui.escapeHtml(m.lockedReason || '') + '</div>';

        return '<div class="member-card" style="flex-direction:column;align-items:stretch;gap:8px;margin-bottom:10px" data-match="' + m.matchId + '">' +
            '<div class="d-flex flex-wrap justify-content-between align-items-start gap-2">' +
            '<div class="grow"><div class="nm">' + Ui.escapeHtml(m.label) + ': ' + Ui.escapeHtml(m.teamAName) + ' vs ' + Ui.escapeHtml(m.teamBName) + '</div>' +
            when + referee + '</div>' +
            '<span class="badge ' + Ui.escapeHtml(m.statusClass) + '">' + Ui.escapeHtml(m.statusLabel) + '</span></div>' +
            editor +
            '<span class="field-error" data-row-error="' + m.matchId + '"></span>' +
            '</div>';
    }

    function roundCard(r, board, min) {
        var editable = board.canEdit && r.matches.some(function (m) { return m.canEdit; });
        var key = r.stageNo + '-' + r.roundNo;
        var bulk = editable && r.matches.length > 1
            ? '<div class="d-flex flex-wrap align-items-end gap-2 mb-3">' +
                '<div class="field m-0"><label for="first-' + key + '">Giờ trận đầu</label>' +
                timeInput('id="first-' + key + '" data-first="' + key + '"', '', min) + '</div>' +
                '<div class="field m-0"><label for="gap-' + key + '">Cách nhau (phút)</label>' +
                '<input id="gap-' + key + '" type="number" class="input" style="max-width:120px" min="0" max="1440" value="60" /></div>' +
                '<button type="button" class="btn btn-ghost" data-round="' + key + '" data-stage="' + r.stageNo + '" data-round-no="' + r.roundNo + '">Xếp cả vòng</button>' +
              '</div>'
            : '';
        var scheduled = r.matches.filter(function (m) { return m.scheduledAt; }).length;
        return '<div class="card-etoms mt-3"><div class="body"><div data-round-head>' +
            '<div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-2">' +
            '<div class="section-title m-0">' + Ui.escapeHtml(r.label) + '</div>' +
            '<span class="rl">' + scheduled + '/' + r.matches.length + ' trận đã có giờ</span></div>' +
            bulk + '</div><div data-round-list="' + key + '"></div>' +
            '</div></div>';
    }

    function render(board) {
        document.getElementById('page-title').textContent = 'Xếp lịch · ' + board.tournamentName;
        document.getElementById('page-sub').textContent = 'Thời gian thi đấu: từ ' + formatTime(board.startAt) +
            (board.endAt ? ' đến ' + formatTime(board.endAt) : '') + '. Điểm danh mở trước giờ thi đấu 30 phút.';

        // Giờ chọn sớm nhất: sau hiện tại 30 phút và không trước ngày khởi tranh.
        var earliest = new Date(Date.now() + 30 * 60000);
        var start = fromServer(board.startAt);
        if (start > earliest) earliest = start;
        var min = toLocalInput(earliest);

        var notice = board.blockedReason ? '<div class="pending-banner">' + Ui.escapeHtml(board.blockedReason) + '</div>' : '';
        var summary = '<div class="card-etoms"><div class="body">' + notice +
            '<div id="schedule-summary">' + (board.matchCount - board.unscheduledCount) + '/' + board.matchCount + ' trận đã có giờ thi đấu.</div>' +
            '<div class="btn-row"><a class="btn btn-ghost" href="/tournament/manage.html?id=' + tournamentId + '">Quản lý giải</a>' +
            '<a class="btn btn-ghost" href="/tournament/referees.html?id=' + tournamentId + '">Gán trọng tài</a></div></div></div>';

        var root = document.getElementById('schedule-root');
        root.innerHTML = board.matchCount
            ? summary + board.rounds.map(function (r) { return roundCard(r, board, min); }).join('')
            : summary.replace('trận đã có giờ thi đấu.', 'trận. Giải chưa có nhánh đấu.');

        root.querySelectorAll('[data-round-head]').forEach(wire);
        // Vòng nhiều trận (64 đội → 32 trận vòng 1): tìm theo đội + phân trang 10 trận (góp ý 27/11).
        // "Xếp cả vòng" vẫn xếp toàn bộ trận của vòng, không chỉ trang đang xem.
        board.rounds.forEach(function (r) {
            var key = r.stageNo + '-' + r.roundNo;
            Ui.listPager(root.querySelector('[data-round-list="' + key + '"]'), {
                items: r.matches, pageSize: 10, listClass: 'schedule-list', placeholder: 'Tìm trận theo tên đội...',
                state: pagerStates[key] = pagerStates[key] || {},
                render: function (m) { return matchRow(m, min); },
                text: function (m) { return m.label + ' ' + m.teamAName + ' ' + m.teamBName + ' ' + (m.refereeName || '') + ' ' + m.statusLabel; },
                after: wire
            });
        });
    }

    // Gắn sự kiện trong một phạm vi (đầu vòng, hoặc trang trận vừa vẽ) để không gắn trùng khi sang trang.
    function wire(scope) {
        scope = scope || document;
        scope.querySelectorAll('input[type=datetime-local]').forEach(function (input) {
            // Báo ngay khi chọn giờ đã qua / sớm hơn mốc cho phép (không đợi bấm Lưu).
            input.addEventListener('change', function () {
                var msg = '';
                var d = input.value ? new Date(input.value) : null;
                if (d && d.getTime() <= Date.now()) msg = 'Không chọn thời gian đã qua.';
                else if (d && input.min && input.value < input.min) msg = 'Giờ thi đấu phải từ ' + formatTime(new Date(input.min).toISOString().replace('Z', '')) + ' trở đi.';
                var holder = input.dataset.time ? document.querySelector('[data-row-error="' + input.dataset.time + '"]') : null;
                if (!holder) {
                    holder = input.nextElementSibling && input.nextElementSibling.classList.contains('live-time-error') ? input.nextElementSibling : null;
                    if (!holder) { holder = document.createElement('span'); holder.className = 'field-error live-time-error'; input.insertAdjacentElement('afterend', holder); }
                }
                holder.textContent = msg;
                input.classList.toggle('is-invalid', !!msg);
            });
            input.addEventListener('focus', function () { var now = toLocalInput(new Date()); if (!input.min || input.min < now) input.min = now; });
            input.addEventListener('click', function () { openPicker(input); });
            input.addEventListener('keydown', function (e) {
                if (e.key === 'Tab') return;
                e.preventDefault();
                if (e.key === 'Enter' || e.key === ' ') openPicker(input);
            });
        });
        scope.querySelectorAll('[data-save]').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var id = btn.dataset.save;
                var value = document.querySelector('[data-time="' + id + '"]').value;
                if (!value) { showRowError(id, 'Vui lòng chọn giờ thi đấu.'); return; }
                if (new Date(value).getTime() <= Date.now()) { showRowError(id, 'Không chọn thời gian đã qua.'); return; }
                save(id, toUtc(value));
            });
        });
        scope.querySelectorAll('[data-clear]').forEach(function (btn) {
            btn.addEventListener('click', async function () {
                var ok = window.etomsConfirm ? await window.etomsConfirm('Bỏ giờ thi đấu của trận này? Hai đội sẽ được báo.') : true;
                if (ok) save(btn.dataset.clear, null);
            });
        });
        scope.querySelectorAll('[data-round]').forEach(function (btn) {
            btn.addEventListener('click', function () { scheduleRound(btn); });
        });
    }

    function showRowError(matchId, message) {
        var el = document.querySelector('[data-row-error="' + matchId + '"]');
        if (el) el.textContent = message;
    }

    async function save(matchId, scheduledAt) {
        Ui.clearAlert(flash());
        try {
            var res = await Api.put('/api/tournaments/' + tournamentId + '/schedule/matches/' + matchId, { scheduledAt: scheduledAt });
            render(res.data);
            Ui.showAlert(flash(), 'success', res.message);
        } catch (err) {
            var msg = (err.fieldErrors && err.fieldErrors.ScheduledAt) || err.message;
            showRowError(matchId, msg);
            Ui.showAlert(flash(), 'danger', msg);
        }
    }

    async function scheduleRound(btn) {
        var key = btn.dataset.round;
        var first = document.getElementById('first-' + key).value;
        if (!first) { Ui.showAlert(flash(), 'danger', 'Vui lòng chọn giờ trận đầu của vòng.'); return; }
        if (new Date(first).getTime() <= Date.now()) { Ui.showAlert(flash(), 'danger', 'Giờ trận đầu của vòng không được ở quá khứ.'); return; }
        Ui.clearAlert(flash());
        try {
            var res = await Api.post('/api/tournaments/' + tournamentId + '/schedule/round', {
                stageNo: parseInt(btn.dataset.stage, 10),
                roundNo: parseInt(btn.dataset.roundNo, 10),
                firstAt: toUtc(first),
                gapMinutes: parseInt(document.getElementById('gap-' + key).value || '0', 10)
            });
            render(res.data.board);
            var skipped = res.data.skipped.length
                ? ' ' + res.data.skipped.join(' ')
                : '';
            Ui.showAlert(flash(), res.data.skipped.length ? 'danger' : 'success', res.message + skipped);
        } catch (err) {
            Ui.showAlert(flash(), 'danger', err.message);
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
        // quiet: làm mới ngầm khi dữ liệu đổi ở nơi khác (thời gian thực 04/12) — lỗi thoáng qua thì giữ nội dung đang hiện.
        async function load(quiet) {
            try {
                var res = await Api.get('/api/tournaments/' + tournamentId + '/schedule');
                render(res.data);
            } catch (err) {
                if (quiet && err.status !== 403 && err.status !== 404) return;
                if (err.status === 404) showEmpty('Không tìm thấy giải đấu', 'Giải không tồn tại.');
                else if (err.status === 403) showEmpty('Bạn không thể xếp lịch cho giải này', 'Chỉ Ban tổ chức của giải được xếp lịch thi đấu.');
                else showEmpty('Không tải được lịch thi đấu', err.message);
            }
        }
        await load();
        if (window.EtomsLive) EtomsLive.watch(null, function () { return load(true); }, { guard: '#schedule-root' });
    });
})();
