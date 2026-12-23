// Lịch sử phán quyết của một trận (/result/history.html?matchId=…): dòng thời gian báo cáo, tranh chấp, phán quyết VAR,
// khiếu nại; đội trưởng còn quyền thì thấy form "Khiếu nại phán quyết" (mỗi phán quyết khiếu nại đúng 1 lần).
// Trang tự vẽ lại khi dữ liệu trận đổi ở nơi khác (EtomsLive) mà không mất chữ đang gõ trong form khiếu nại.
(function () {
    var matchId = null;
    var trail = null;   // dữ liệu lần tải gần nhất

    // ===== Vẽ =====

    function eventsHtml(events) {
        if (!events.length) {
            return '<div class="card-etoms"><div class="empty"><h3>Chưa có sự kiện nào</h3><p>Trận đấu chưa có báo cáo hoặc phán quyết nào được ghi nhận.</p></div></div>';
        }
        return '<div class="d-grid gap-3">' + events.map(function (e) {
            var pending = e.kind === 'APPEAL_PENDING';   // khiếu nại đang chờ: máy chủ không lưu giờ gửi nên không in giờ
            return '<div class="card-etoms"><div class="body" style="padding:16px 20px;border-left:3px solid ' + (pending ? 'var(--gold)' : 'var(--primary)') + ';border-radius:0 14px 14px 0">' +
                '<div class="d-flex flex-wrap justify-content-between align-items-start gap-2">' +
                '<div class="fw-bold">' + Ui.escapeHtml(e.title) + '</div>' +
                (pending ? '' : '<span class="text-muted-2 text-small">' + Ui.fmtDateTime(e.at) + '</span>') + '</div>' +
                (e.detail ? '<div style="color:var(--muted);font-size:.9rem;margin-top:6px">' + Ui.escapeHtml(e.detail) + '</div>' : '') +
                (e.actorName ? '<div style="color:var(--muted-2);font-size:.82rem;margin-top:4px">Bởi: ' + Ui.escapeHtml(e.actorName) + '</div>' : '') +
                '</div></div>';
        }).join('') + '</div>';
    }

    function appealFormHtml(t) {
        if (t.appealableDisputeId == null || !t.canAppeal) return '';
        return '<div class="card-etoms form-narrow mt-4"><div class="body">' +
            '<div class="section-title mt-0">Khiếu nại phán quyết</div>' +
            '<div class="section-sub">Đội trưởng của 1 trong 2 đội được khiếu nại đúng 1 lần cho phán quyết trên.</div>' +
            '<form id="appeal-form">' +
            '<div class="field"><label>Căn cứ khiếu nại <span class="req">*</span></label>' +
            '<textarea name="Reason" class="input" rows="4" minlength="10" maxlength="1000" required placeholder="Nêu rõ vì sao bạn cho rằng phán quyết chưa đúng"></textarea>' +
            '<span class="field-error" data-field-error="Reason"></span></div>' +
            '<div class="btn-row"><button type="submit" class="btn btn-ghost text-gold">Gửi khiếu nại</button></div>' +
            '</form></div></div>';
    }

    function render(t) {
        var root = document.getElementById('history-root');
        // Giữ chữ đang gõ dở trong ô khiếu nại khi trang tự vẽ lại.
        var typed = root.querySelector('#appeal-form [name="Reason"]');
        typed = typed ? typed.value : '';

        root.innerHTML =
            '<div class="page-head"><h1>Lịch sử phán quyết</h1><p><strong class="text-ink">' + Ui.escapeHtml(t.teamAName) + '</strong> vs <strong class="text-ink">' + Ui.escapeHtml(t.teamBName) + '</strong></p></div>' +
            '<div class="btn-row mb-4"><a class="btn btn-ghost" href="/result/evidence.html?matchId=' + matchId + '">Xem minh chứng</a></div>' +
            eventsHtml(t.events) + appealFormHtml(t);

        var box = root.querySelector('#appeal-form [name="Reason"]');
        if (box && typed) box.value = typed;
    }

    // ===== Tải =====

    // quiet: làm mới ngầm khi dữ liệu đổi ở nơi khác — lỗi thoáng qua thì giữ nội dung đang hiện.
    async function load(quiet) {
        var root = document.getElementById('history-root');
        try {
            trail = await Api.get('/api/matches/' + matchId + '/result/history');
            render(trail);
        } catch (err) {
            if (quiet && err.status !== 403 && err.status !== 404) return;
            if (err.status === 404) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không tìm thấy trận đấu</h3></div></div>';
            else root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Có lỗi xảy ra</h3><p>' + Ui.escapeHtml(err.message) + '</p></div></div>';
        }
    }

    // ===== Gửi khiếu nại =====

    async function onSubmit(e) {
        var form = e.target;
        if (form.id !== 'appeal-form') return;
        e.preventDefault();
        var flash = document.getElementById('flash');
        var btn = form.querySelector('button[type="submit"]');
        Ui.clearAlert(flash);
        Ui.clearFieldErrors(form);
        btn.disabled = true;   // chặn bấm hai lần: lần hai sẽ bị báo "đã khiếu nại một lần"
        try {
            var res = await Api.post('/api/disputes/' + trail.appealableDisputeId + '/appeal', { Reason: form.querySelector('[name="Reason"]').value });
            form.reset();
            Ui.showAlert(flash, 'success', res.message);
            await load(true);   // form tự ẩn vì đã hết quyền khiếu nại
        } catch (err) {
            btn.disabled = false;
            Ui.showAlert(flash, 'danger', err.message);
            Ui.applyFieldErrors(form, err.fieldErrors);
        }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        Ui.consumeFlash(document.getElementById('flash'));
        matchId = Ui.qsInt('matchId');
        var root = document.getElementById('history-root');
        if (!matchId) { root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Thiếu mã trận</h3></div></div>'; return; }
        root.addEventListener('submit', onSubmit);   // gắn một lần, form vẽ lại vẫn bắt được
        await load();
        if (window.EtomsLive) EtomsLive.watch(null, function () { return load(true); });
    });
})();
