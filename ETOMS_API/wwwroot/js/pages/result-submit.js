// Trang báo cáo tỉ số mù (/result/submit.html?matchId=) — luồng 6 bước 1 (RES-01 / UC-27): đội trưởng chọn đội thắng
// từng ván + đính kèm minh chứng. Hai báo cáo khớp nhau thì trận tự xác nhận, lệch thì chuyển tranh chấp (máy chủ quyết định).
(function () {
    var matchId = null;

    // RES-03 (UC-29): hạn nộp công bố cùng lịch trận; quá hạn thì trận chuyển tranh chấp.
    function deadlineNote(iso) {
        var text = Ui.fmtDateTime(iso);
        if (!text) return '';
        return '<div class="pending-banner">Hạn nộp báo cáo: <b>' + Ui.escapeHtml(text) + '</b>. Quá hạn mà chưa đủ hai báo cáo, trận sẽ chuyển cho Trọng tài phân xử.</div>';
    }

    // Mỗi ván một ô chọn: đội bạn thắng / đối thủ thắng / chưa đánh (ván không cần đánh vì đã phân thắng thua).
    function gameRowsHtml(page) {
        var html = '';
        for (var i = 1; i <= page.bestOf; i++) {
            html += '<div class="pg-row"><span class="pg-no">Ván ' + i + '</span>' +
                '<select class="select" name="game-' + i + '" aria-label="Đội thắng ván ' + i + '">' +
                '<option value="">— Không đánh / chưa đánh —</option>' +
                '<option value="M">' + Ui.escapeHtml(page.myTeamName) + ' (đội bạn) thắng</option>' +
                '<option value="O">' + Ui.escapeHtml(page.opponentTeamName) + ' thắng</option></select></div>';
        }
        return html;
    }

    // Góp ý 09/12: chọn lần lượt từng ván; một đội thắng đủ số ván (vd thắng 2 ván đầu của Bo3) thì các ván sau tự khóa
    // "Không cần đánh" — không chọn nhầm được ván không diễn ra. Ván trước còn trống thì ván sau chưa mở.
    function syncRows(page) {
        var need = Math.floor(page.bestOf / 2) + 1, mine = 0, opp = 0, open = true, decided = false, blank = 0;
        for (var i = 1; i <= page.bestOf; i++) {
            var sel = document.querySelector('[name="game-' + i + '"]');
            if (!open) {
                sel.value = ''; sel.disabled = true;
                sel.options[0].text = decided ? '— Không cần đánh (đã có đội thắng ' + need + ' ván) —' : '— Chọn kết quả ván ' + blank + ' trước —';
                continue;
            }
            sel.disabled = false;
            sel.options[0].text = '— Không đánh / chưa đánh —';
            if (!sel.value) { open = false; blank = i; continue; }
            if (sel.value === 'M') mine++; else opp++;
            if (mine >= need || opp >= need) { open = false; decided = true; }
        }
    }

    // Đếm tỉ số chung cuộc từ các ván + kiểm đúng luật BoN (máy chủ kiểm lại).
    function tally(page) {
        var need = Math.floor(page.bestOf / 2) + 1, winners = [], mine = 0, opp = 0, error = null, gap = false;
        for (var i = 1; i <= page.bestOf; i++) {
            var v = document.querySelector('[name="game-' + i + '"]').value;
            if (!v) { gap = true; continue; }
            if (gap) { error = 'Ván ' + i + ' có kết quả nhưng ván trước đó để trống — chọn liên tục từ ván 1.'; break; }
            if (mine >= need || opp >= need) { error = 'Đã có đội thắng ' + need + ' ván trước ván ' + i + ' — trận kết thúc ở đó, bỏ chọn ván ' + i + '.'; break; }
            winners.push(v); if (v === 'M') mine++; else opp++;
        }
        if (!error && !winners.length) error = 'Chọn đội thắng của từng ván đã đánh.';
        else if (!error && mine < need && opp < need) error = 'Bo' + page.bestOf + ' cần một đội thắng ' + need + ' ván — chọn đủ các ván đã đánh.';
        var box = document.getElementById('pg-total');
        if (box) box.innerHTML = error ? '<span class="hint">' + Ui.escapeHtml(error) + '</span>'
            : 'Tỉ số chung cuộc (hệ thống tự tính): <b>' + Ui.escapeHtml(page.myTeamName) + ' ' + mine + ' – ' + opp + ' ' + Ui.escapeHtml(page.opponentTeamName) + '</b>';
        return { winners: winners, mine: mine, opp: opp, error: error };
    }

    function render(page) {
        var root = document.getElementById('submit-root');

        if (!page.canSubmit) {
            root.innerHTML =
                '<div class="page-head"><h1>Báo cáo tỉ số mù</h1>' +
                '<p>' + Ui.escapeHtml(page.tournamentName) + ' · Bo' + page.bestOf + ' · <strong class="text-ink">' + Ui.escapeHtml(page.myTeamName) + '</strong> vs ' + Ui.escapeHtml(page.opponentTeamName) + '</p></div>' +
                '<div class="card-etoms"><div class="empty"><h3>Không thể nộp báo cáo</h3><p>' + Ui.escapeHtml(page.cannotSubmitReason) + '</p>' +
                '<a class="btn btn-ghost" href="/result/evidence.html?matchId=' + page.matchId + '">Xem minh chứng trận này</a></div></div>';
            return;
        }

        root.innerHTML =
            '<div class="page-head"><h1>Báo cáo tỉ số mù</h1>' +
            '<p>' + Ui.escapeHtml(page.tournamentName) + ' · Bo' + page.bestOf + ' · <strong class="text-ink">' + Ui.escapeHtml(page.myTeamName) + '</strong> vs ' + Ui.escapeHtml(page.opponentTeamName) + '</p></div>' +
            deadlineNote(page.reportDeadlineAt) +
            '<div class="dev-banner">Đây là báo cáo <strong>mù</strong> (Blind Dual-Reporting): bạn sẽ KHÔNG thấy tỉ số, minh chứng hay việc đội kia đã nộp hay chưa ' +
            'cho tới khi cả hai đội cùng nộp xong. Báo cáo sau khi xác nhận <strong>không thể sửa hoặc rút lại</strong>.</div>' +
            '<div id="flash"></div>' +
            '<div class="card-etoms form-narrow"><div class="body">' +
            '<form id="submit-form" novalidate>' +
            // Góp ý GVHD 30/11: báo cáo TỪNG VÁN — tỉ số chung cuộc hệ thống tự đếm, khi hai đội lệch thì so được từng ván.
            '<div class="field"><label>Kết quả từng ván (Bo' + page.bestOf + ' — đội thắng ' + (Math.floor(page.bestOf / 2) + 1) + ' ván) <span class="req">*</span></label>' +
            '<div class="pg-list">' + gameRowsHtml(page) + '</div>' +
            '<div class="pg-total" id="pg-total"></div>' +
            '<span class="field-error" data-field-error="GameWinners"></span></div>' +
            '<div class="field"><label>Minh chứng — ảnh, video hoặc file replay <span class="req">*</span></label>' +
            '<input type="file" name="evidenceFiles" class="input" multiple accept=".jpg,.jpeg,.png,.webp,.mp4,.webm,.mov,.rofl,.dem" required />' +
            '<div class="hint">Ảnh tối đa 8MB, video tối đa 100MB, file replay tối đa 30MB. Có thể chọn nhiều file.</div>' +
            '<span class="field-error" data-field-error="evidenceFiles"></span></div>' +
            '<div class="alert" style="background:rgba(246,167,35,.1);border:1px solid rgba(246,167,35,.3);color:var(--warn);margin-top:18px">Nộp kết quả? Báo cáo đã nộp không thể sửa hoặc rút lại.</div>' +
            '<div class="btn-row"><button type="submit" class="btn btn-primary">Xác nhận nộp báo cáo</button>' +
            '<a href="/bracket/view.html?id=' + page.tournamentId + '" class="btn btn-ghost">Hủy</a></div>' +
            '</form></div></div>';

        var form = document.getElementById('submit-form');
        var flash = document.getElementById('flash');
        form.addEventListener('change', function () { syncRows(page); tally(page); });
        syncRows(page);
        tally(page);
        form.addEventListener('submit', async function (e) {
            e.preventDefault();
            Ui.clearAlert(flash);
            Ui.clearFieldErrors(form);
            var t = tally(page);
            if (t.error) { Ui.applyFieldErrors(form, { GameWinners: t.error }); return; }
            var fd = new FormData();
            fd.append('MyScore', t.mine);
            fd.append('OpponentScore', t.opp);
            fd.append('GameWinners', t.winners.join(','));
            Array.from(form.querySelector('[name="evidenceFiles"]').files).forEach(function (f) { fd.append('evidenceFiles', f); });
            // Tải minh chứng có thể mất vài giây: khóa nút để không gửi hai lần (lần hai sẽ báo "Đội của bạn đã nộp báo cáo").
            var btn = form.querySelector('[type="submit"]');
            btn.disabled = true;
            try {
                var res = await Api.postForm('/api/matches/' + matchId + '/result/submission', fd);
                // 19/12: báo cáo lệch nhau → trận chuyển sang tranh chấp: báo bằng màu đỏ, không dùng màu xanh "thành công".
                Ui.setFlash(res.message, /chưa khớp|tranh chấp/i.test(res.message || '') ? 'danger' : 'success');
                location.href = '/result/evidence.html?matchId=' + matchId;
            } catch (err) {
                btn.disabled = false;
                Ui.applyFieldErrors(form, err.fieldErrors);
                Ui.showAlert(flash, 'danger', err.message);
            }
        });
    }

    document.addEventListener('DOMContentLoaded', async function () {
        matchId = Ui.qsInt('matchId');
        var root = document.getElementById('submit-root');
        if (!matchId) { root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Thiếu mã trận</h3></div></div>'; return; }
        var me = await Ui.requireAuth();
        if (!me) return;
        // quiet: làm mới ngầm khi dữ liệu đổi ở nơi khác (thời gian thực 04/12) — lỗi thoáng qua thì giữ nội dung đang hiện.
        async function load(quiet) {
            try {
                var page = await Api.get('/api/matches/' + matchId + '/result/submission');
                // Làm mới ngầm khi đội trưởng đang điền form: giữ nguyên các ván đã chọn và tệp đã đính kèm (trước đây
                // dữ liệu đổi ở nơi khác là form bị vẽ lại trắng). Chỉ vẽ lại khi trang chuyển trạng thái (mở / đóng báo cáo).
                if (quiet && page.canSubmit && document.getElementById('submit-form')) return;
                render(page);
            } catch (err) {
                if (quiet && err.status !== 403 && err.status !== 404) return;
                if (err.status === 404) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không tìm thấy trận đấu</h3></div></div>';
                else root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Có lỗi xảy ra</h3><p>' + Ui.escapeHtml(err.message) + '</p></div></div>';
            }
        }
        await load();
        if (window.EtomsLive) EtomsLive.watch(null, function () { return load(true); }, { guard: '#submit-root' });
    });
})();
