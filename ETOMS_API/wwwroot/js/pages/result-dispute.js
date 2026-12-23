(function () {
    var disputeId = null;

    function pad2(n) { return String(n).padStart(2, '0'); }
    function fmtDateTime(iso) {
        var d = new Date(/Z$|[+-]\d\d:\d\d$/.test(iso) ? iso : iso + 'Z'); // máy chủ trả giờ UTC không kèm Z
        return pad2(d.getDate()) + '/' + pad2(d.getMonth() + 1) + '/' + d.getFullYear() + ' ' + pad2(d.getHours()) + ':' + pad2(d.getMinutes());
    }
    function fmtTime(iso) {
        var d = new Date(/Z$|[+-]\d\d:\d\d$/.test(iso) ? iso : iso + 'Z'); // máy chủ trả giờ UTC không kèm Z
        return pad2(d.getHours()) + ':' + pad2(d.getMinutes());
    }
    function reasonLabel(r) {
        return r === 'FLAGGED' ? 'Bị cắm cờ nghi vấn' : r === 'CONFLICTING_REPORT' ? 'Hai báo cáo lệch nhau' : 'Hết hạn báo cáo';
    }
    // Hai đội khai giống hệt nhau từng ván nhưng khác tỉ số trọng tài ghi trực tiếp: nói rõ lệch với trọng tài.
    function openReasonText(d) {
        var g = (d.games || []).filter(function (x) { return x.byTeamA || x.byTeamB; });
        if (d.openReason === 'CONFLICTING_REPORT' && g.length > 0 &&
            g.every(function (x) { return x.byTeamA === x.byTeamB; }) && g.some(function (x) { return !x.agreed; }))
            return 'Báo cáo hai đội khớp nhau nhưng lệch tỉ số trọng tài ghi trực tiếp';
        // 14/12: hai báo cáo lệch nhau mà trọng tài đã ghi tỉ số trực tiếp → nói rõ đội nào khớp trọng tài (TH5) hay cả hai lệch (TH4)
        var lv = liveTotal(d);
        if (d.openReason === 'CONFLICTING_REPORT' && lv && (d.reports || []).length >= 2) {
            var ok = d.reports.filter(function (r) { return r.scoreA === lv.a && r.scoreB === lv.b; });
            if (ok.length === 1) {
                var bad = d.reports.filter(function (r) { return r !== ok[0]; })[0];
                return 'Báo cáo của ' + ok[0].teamName + ' khớp trọng tài (' + lv.a + '-' + lv.b + '), báo cáo của ' + bad.teamName + ' lệch';
            }
            if (!ok.length) return 'Hai báo cáo lệch nhau và đều lệch tỉ số trọng tài ghi trực tiếp (' + lv.a + '-' + lv.b + ')';
        }
        return reasonLabel(d.openReason);
    }
    // Tỉ số chung cuộc theo các ván trọng tài ghi trực tiếp (null nếu trọng tài chưa ghi ván nào)
    function liveTotal(d) {
        var a = 0, b = 0, any = false;
        (d.games || []).forEach(function (x) { if (x.live === 'A') { a++; any = true; } else if (x.live === 'B') { b++; any = true; } });
        return any ? { a: a, b: b } : null;
    }
    function statusLabel(s) {
        return s === 'UNDER_REVIEW' ? 'Đang xem xét' : s === 'RESOLVED' ? 'Đã phán quyết' : s === 'CLOSED' ? 'Đã đóng' : 'Mới mở';
    }
    function statusBadgeClass(s) {
        return s === 'UNDER_REVIEW' ? 'badge-active' : s === 'RESOLVED' ? 'badge-gold' : 'badge-soft';
    }

    // 12/12: bố cục đối chiếu — đầu trang (trận, trạng thái, số liệu) · hai cột báo cáo + minh chứng của hai đội ·
    // so từng ván · khu ra phán quyết trải rộng phía dưới. Chỉ đổi cách trình bày; dữ liệu, tên trường form, luật kiểm như cũ.
    function fileIcon(t) {
        return t === 'VIDEO' ? 'ti-video' : t === 'REPLAY' ? 'ti-device-gamepad-2' : t === 'IMAGE' ? 'ti-photo' : 'ti-file-text';
    }
    function fileLabel(t) {
        return t === 'VIDEO' ? 'Video' : t === 'REPLAY' ? 'Bản ghi trận' : t === 'IMAGE' ? 'Ảnh chụp' : 'Tài liệu';
    }
    function evidenceHtml(files) {
        if (!files || !files.length) return '<div class="dp-noev"><i class="ti ti-photo-off" aria-hidden="true"></i>Không đính kèm minh chứng</div>';
        return '<div class="dp-ev">' + files.map(function (f) {
            var url = Ui.safeUrl ? Ui.safeUrl(f.fileUrl) : f.fileUrl;
            var thumb = f.fileType === 'IMAGE'
                ? '<span class="dp-ev-thumb" style="background-image:url(\'' + Ui.escapeHtml(url) + '\')"></span>'
                : '<span class="dp-ev-thumb is-icon"><i class="ti ' + fileIcon(f.fileType) + '" aria-hidden="true"></i></span>';
            return '<a class="dp-ev-item" href="' + Ui.escapeHtml(url) + '" target="_blank" rel="noopener">' + thumb +
                '<span class="dp-ev-name">' + fileLabel(f.fileType) + '<i class="ti ti-external-link" aria-hidden="true"></i></span></a>';
        }).join('') + '</div>';
    }

    function render(d) {
        var root = document.getElementById('dispute-root');
        var reports = d.reports || [];
        // Ghép báo cáo theo đội (A trái, B phải); tên không khớp thì theo thứ tự nộp
        var repA = reports.filter(function (r) { return r.teamName === d.teamAName; })[0] || null;
        var repB = reports.filter(function (r) { return r.teamName === d.teamBName; })[0] || null;
        if (!repA && !repB && reports.length) { repA = reports[0]; repB = reports[1] || null; }

        var perGame = d.games && d.games.length > 0;
        function sideName(s) { return s === 'A' ? d.teamAName : s === 'B' ? d.teamBName : '—'; }
        var shownGames = perGame ? d.games.filter(function (g) { return g.byTeamA || g.byTeamB || g.live; }) : [];
        var diffGames = shownGames.filter(function (g) { return !g.agreed; }).length;
        var evCount = reports.reduce(function (n, r) { return n + ((r.files || []).length); }, 0);
        var done = d.status === 'RESOLVED' || d.status === 'CLOSED';

        var flaggedBanner = d.openReason === 'FLAGGED'
            ? '<div class="dp-flag"><i class="ti ti-flag-3" aria-hidden="true"></i><div>Bị cắm cờ bởi <strong>' + Ui.escapeHtml(d.flaggedByName) + '</strong> — loại: ' +
              Ui.escapeHtml(d.flagCategory) + '.<br>Lý do: ' + Ui.escapeHtml(d.flagNote) + '</div></div>'
            : '';

        function reportCard(rep, teamName, side) {
            if (!rep) return '<article class="dp-report is-missing dp-' + side + '"><header class="dp-report-head"><span class="dp-side-tag">Đội ' + side.toUpperCase() + '</span>' +
                '<h3>' + Ui.escapeHtml(teamName) + '</h3></header><div class="dp-missing"><i class="ti ti-clock-x" aria-hidden="true"></i>Không nộp báo cáo trước hạn</div></article>';
            return '<article class="dp-report dp-' + side + '">' +
                '<header class="dp-report-head"><span class="dp-side-tag">Đội ' + side.toUpperCase() + '</span><h3>' + Ui.escapeHtml(teamName) + '</h3>' +
                '<span class="dp-time"><i class="ti ti-clock" aria-hidden="true"></i>Nộp lúc ' + fmtDateTime(rep.submittedAt) + '</span></header>' +
                '<div class="dp-claim"><span class="dp-claim-k">Khai tỉ số</span><div class="dp-claim-score">' +
                '<span class="dp-claim-team">' + Ui.escapeHtml(d.teamAName) + '</span><b>' + rep.scoreA + '<i>–</i>' + rep.scoreB + '</b>' +
                '<span class="dp-claim-team">' + Ui.escapeHtml(d.teamBName) + '</span></div></div>' +
                '<div class="dp-ev-k">Minh chứng (' + (rep.files || []).length + ')</div>' + evidenceHtml(rep.files) +
                '</article>';
        }
        var versusHtml = '<section class="dp-sec"><h2 class="dp-h2"><i class="ti ti-file-report" aria-hidden="true"></i>Hai báo cáo</h2>' +
            '<div class="dp-versus">' + reportCard(repA, d.teamAName, 'a') + '<div class="dp-vs" aria-hidden="true">VS</div>' + reportCard(repB, d.teamBName, 'b') + '</div></section>';

        // Góp ý GVHD 30/11: so TỪNG VÁN giữa hai báo cáo (và tỉ số trực tiếp trọng tài ghi nếu có).
        function chip(s) { return s ? '<span class="dp-chip dp-chip-' + s.toLowerCase() + '">' + Ui.escapeHtml(sideName(s)) + '</span>' : '<span class="dp-chip is-empty">—</span>'; }
        var gamesHtml = !perGame ? '' :
            '<section class="dp-sec"><h2 class="dp-h2"><i class="ti ti-arrows-diff" aria-hidden="true"></i>Đối chiếu từng ván</h2>' +
            '<div class="dp-games"><div class="dp-game dp-game-head"><span>Ván</span><span>' + Ui.escapeHtml(d.teamAName) + ' khai</span><span>' +
            Ui.escapeHtml(d.teamBName) + ' khai</span><span>Trọng tài ghi trực tiếp</span><span>Kết luận</span></div>' +
            shownGames.map(function (g) {
                // 14/12: ván lệch mà trọng tài đã ghi → nêu đội khai đúng theo trọng tài (một đội khớp, một đội lệch)
                var rightSide = g.live && g.byTeamA !== g.byTeamB ? (g.byTeamA === g.live ? 'A' : g.byTeamB === g.live ? 'B' : null) : null;
                var st = g.agreed ? '<span class="badge badge-active">Khớp</span>'
                    : g.byTeamA && g.byTeamA === g.byTeamB ? '<span class="badge badge-danger">Lệch trọng tài</span>'
                    : rightSide ? '<span class="badge badge-danger">Lệch</span><small class="dp-game-why"><b>' + Ui.escapeHtml(sideName(rightSide)) + '</b> khớp trọng tài</small>'
                    : '<span class="badge badge-danger">Lệch</span>';
                return '<div class="dp-game' + (g.agreed ? '' : ' is-diff') + '"><span class="dp-game-no">Ván ' + g.gameNo + '</span>' +
                    '<span data-k="' + Ui.escapeHtml(d.teamAName) + ' khai">' + chip(g.byTeamA) + '</span>' +
                    '<span data-k="' + Ui.escapeHtml(d.teamBName) + ' khai">' + chip(g.byTeamB) + '</span>' +
                    '<span data-k="Trọng tài">' + chip(g.live) + '</span><span>' + st + '</span></div>';
            }).join('') + '</div>' +
            '<p class="dp-note">Ván hai đội khai giống nhau và khớp tỉ số trọng tài ghi trực tiếp được hệ thống giữ nguyên; các ván lệch (kể cả hai đội khai giống nhau nhưng khác trọng tài) cần xem minh chứng.</p></section>';

        var chatHtml = '';
        if (d.chatLog && d.chatLog.length) {
            chatHtml = '<section class="dp-sec"><h2 class="dp-h2"><i class="ti ti-messages" aria-hidden="true"></i>Log chat phòng đấu</h2><div class="dp-chat">' +
                d.chatLog.map(function (c) {
                    return '<div class="dp-msg"><span class="dp-msg-av" aria-hidden="true">' + Ui.escapeHtml((c.senderName || '?').trim().charAt(0).toUpperCase()) + '</span>' +
                        '<div><div class="dp-msg-meta"><strong>' + Ui.escapeHtml(c.senderName) + '</strong><span>' + fmtTime(c.sentAt) + '</span></div>' +
                        '<div class="dp-msg-body">' + Ui.escapeHtml(c.content) + '</div></div></div>';
                }).join('') + '</div></section>';
        }

        var resolvedHtml = '';
        if (done) {
            resolvedHtml = '<section class="dp-sec dp-verdict-done"><h2 class="dp-h2"><i class="ti ti-gavel" aria-hidden="true"></i>Phán quyết đã ghi nhận</h2>' +
                '<div class="dp-final"><span class="dp-claim-team">' + Ui.escapeHtml(d.teamAName) + '</span><b>' + (d.finalScoreA == null ? '–' : d.finalScoreA) + '<i>–</i>' +
                (d.finalScoreB == null ? '–' : d.finalScoreB) + '</b><span class="dp-claim-team">' + Ui.escapeHtml(d.teamBName) + '</span></div>' +
                '<p class="dp-reason">' + Ui.escapeHtml(d.rulingReason) + '</p>' +
                '<div class="dp-by"><i class="ti ti-user-check" aria-hidden="true"></i>Bởi ' + Ui.escapeHtml(d.resolvedByName) + (d.resolvedAt ? ' lúc ' + fmtDateTime(d.resolvedAt) : '') + '</div></section>';
        }

        var ruleFormHtml = '';
        if (d.canRule) {
            ruleFormHtml =
                '<section class="dp-sec dp-verdict" id="ra-phan-quyet"><h2 class="dp-h2"><i class="ti ti-gavel" aria-hidden="true"></i>Ra phán quyết</h2>' +
                '<p class="dp-note mt-0">Chọn kết luận và ghi lý do. Đội được xử thắng sẽ tự vào trận sau của nhánh đấu.</p>' +
                '<form id="force-form" novalidate><div class="dp-verdict-grid"><div>' +
                '<div class="dp-step">1. Kết luận</div>' +
                '<div class="ruling-options dp-options">' +
                '<label class="ruling-option"><input type="radio" name="Outcome" value="SCORE" checked /> <span><b><i class="ti ti-scoreboard" aria-hidden="true"></i>Chốt tỉ số</b><small>Nhập tỉ số cuối cùng; đội nhiều điểm hơn thắng.</small></span></label>' +
                '<label class="ruling-option"><input type="radio" name="Outcome" value="CHEAT" /> <span><b><i class="ti ti-user-x" aria-hidden="true"></i>Một đội gian lận</b><small>Đội vi phạm bị tước quyền thi đấu (rời giải); đối thủ thắng và đi tiếp.</small></span></label>' +
                '<label class="ruling-option"><input type="radio" name="Outcome" value="VOID" /> <span><b><i class="ti ti-ban" aria-hidden="true"></i>Hủy kết quả</b><small>Không đội nào thắng (cả hai vi phạm). Sau đó Ban tổ chức xử thắng trắng hoặc cho đấu lại ở trang trận.</small></span></label>' +
                '</div></div><div>' +
                '<div class="dp-step">2. Chi tiết</div>' +
                (perGame
                    // Góp ý GVHD 30/11: phán quyết TỪNG VÁN — ván hai đội khai giống nhau giữ nguyên, chỉ chọn đội thắng ở ván lệch;
                    // tỉ số chung cuộc hệ thống tự tính.
                    ? '<div data-outcome="SCORE"><div class="pg-list">' + d.games.map(function (g) {
                        if (g.agreed) return '<div class="pg-row"><span class="pg-no">Ván ' + g.gameNo + '</span><span class="pg-fixed">' + Ui.escapeHtml(sideName(g.byTeamA)) + ' thắng <span class="badge badge-active ms-1">Khớp</span></span>' +
                            '<input type="hidden" name="rg-' + g.gameNo + '" value="' + g.byTeamA + '"></div>';
                        var pre = g.live || '';
                        return '<div class="pg-row"><span class="pg-no">Ván ' + g.gameNo + '</span><select class="select" name="rg-' + g.gameNo + '">' +
                            '<option value="">— Không đánh —</option>' +
                            '<option value="A"' + (pre === 'A' ? ' selected' : '') + '>' + Ui.escapeHtml(d.teamAName) + ' thắng</option>' +
                            '<option value="B"' + (pre === 'B' ? ' selected' : '') + '>' + Ui.escapeHtml(d.teamBName) + ' thắng</option></select></div>';
                    }).join('') + '</div><div class="pg-total" id="rg-total"></div><span class="field-error" data-field-error="GameWinners"></span>' +
                    '<input type="hidden" name="ScoreA"><input type="hidden" name="ScoreB"><span class="field-error" data-field-error="ScoreA"></span></div>'
                    : '<div class="row g-3" data-outcome="SCORE"><div class="col-6"><label>Tỉ số ' + Ui.escapeHtml(d.teamAName) + '</label>' +
                    '<input name="ScoreA" type="number" min="0" max="50" class="input" /></div>' +
                    '<div class="col-6"><label>Tỉ số ' + Ui.escapeHtml(d.teamBName) + '</label>' +
                    '<input name="ScoreB" type="number" min="0" max="50" class="input" /></div>' +
                    '<span class="field-error col-12" data-field-error="ScoreA"></span></div>') +
                '<div class="field" data-outcome="CHEAT" hidden><label>Đội vi phạm</label><select name="CheatTeam" class="select">' +
                '<option value="' + Number(d.teamAId) + '">' + Ui.escapeHtml(d.teamAName) + '</option>' +
                '<option value="' + Number(d.teamBId) + '">' + Ui.escapeHtml(d.teamBName) + '</option></select>' +
                '<span class="field-error" data-field-error="DisqualifyTeamId"></span></div>' +
                '<div class="dp-void-note" data-outcome="VOID" hidden><i class="ti ti-alert-triangle" aria-hidden="true"></i>Trận không có đội thắng; nhánh đấu dừng ở trận này cho tới khi Ban tổ chức xử lý tiếp.</div>' +
                '<div class="field mt-3"><label>Lý do phán quyết <span class="req">*</span></label>' +
                '<textarea name="Reason" class="input" rows="4" minlength="10" maxlength="1000" required placeholder="Căn cứ vào minh chứng/chat log nào để ra quyết định này"></textarea>' +
                '<span class="field-error" data-field-error="Reason"></span></div>' +
                '<div class="btn-row"><button type="submit" class="btn btn-primary"><i class="ti ti-gavel" aria-hidden="true"></i>Ghi nhận phán quyết</button></div>' +
                '</div></div></form></section>';
        }

        var appealFormHtml = '';
        if (d.appealStatus === 'PENDING') {
            appealFormHtml =
                '<section class="dp-sec dp-verdict"><h2 class="dp-h2"><i class="ti ti-message-report" aria-hidden="true"></i>Khiếu nại đang chờ xử lý</h2>' +
                '<p class="dp-reason">' + Ui.escapeHtml(d.appealReason) + '</p>' +
                '<form id="appeal-decision-form">' +
                '<div class="field"><label>Tỉ số mới (nếu chấp nhận khiếu nại)</label><div class="row g-2">' +
                '<div class="col-6"><input name="NewScoreA" type="number" min="0" max="50" class="input" placeholder="' + Ui.escapeHtml(d.teamAName) + '" /></div>' +
                '<div class="col-6"><input name="NewScoreB" type="number" min="0" max="50" class="input" placeholder="' + Ui.escapeHtml(d.teamBName) + '" /></div>' +
                '<span class="field-error col-12" data-field-error="NewScoreA"></span></div></div>' +
                '<div class="field"><label>Kết luận <span class="req">*</span></label>' +
                '<textarea name="OutcomeNote" class="input" rows="3" minlength="10" maxlength="1000" required></textarea>' +
                '<span class="field-error" data-field-error="OutcomeNote"></span></div>' +
                '<div class="btn-row">' +
                '<button type="button" class="btn btn-primary" data-upheld="true">Chấp nhận khiếu nại</button>' +
                '<button type="button" class="btn btn-ghost" data-upheld="false">Bác khiếu nại</button>' +
                '</div></form></section>';
        }

        function stat(icon, k, v, cls) {
            return '<div class="dp-stat' + (cls ? ' ' + cls : '') + '"><i class="ti ' + icon + '" aria-hidden="true"></i><div><b>' + v + '</b><span>' + k + '</span></div></div>';
        }
        root.innerHTML =
            '<nav class="nr-crumb dp-crumb" aria-label="Đường dẫn"><a href="/result/disputes.html">Hàng đợi tranh chấp</a><i class="ti ti-chevron-right" aria-hidden="true"></i><span>Tranh chấp #' + Number(d.disputeId || disputeId) + '</span></nav>' +
            '<header class="dp-head"><div class="dp-head-main">' +
            '<div class="dp-badges"><span class="badge ' + statusBadgeClass(d.status) + '">' + statusLabel(d.status) + '</span>' +
            '<span class="dp-reason-tag"><i class="ti ti-alert-octagon" aria-hidden="true"></i>' + Ui.escapeHtml(openReasonText(d)) + '</span></div>' +
            '<h1 class="dp-title"><span>' + Ui.escapeHtml(d.teamAName) + '</span><i>vs</i><span>' + Ui.escapeHtml(d.teamBName) + '</span></h1>' +
            '<div class="dp-sub">Trận #' + Number(d.matchId) + (d.bestOf ? ' · Bo' + Number(d.bestOf) : '') + '</div></div>' +
            '<div class="dp-stats">' +
            stat('ti-file-report', 'Báo cáo đã nộp', reports.length + '/2', reports.length < 2 ? 'is-warn' : '') +
            (perGame ? stat('ti-arrows-diff', 'Ván lệch', diffGames + '/' + shownGames.length, diffGames ? 'is-danger' : 'is-ok') : '') +
            stat('ti-paperclip', 'Minh chứng', evCount, '') +
            stat(done ? 'ti-circle-check' : 'ti-hourglass', 'Tình trạng', done ? 'Đã xử lý' : 'Chờ phán quyết', done ? 'is-ok' : '') +
            '</div></header>' +
            flaggedBanner + versusHtml + gamesHtml + chatHtml + resolvedHtml + ruleFormHtml + appealFormHtml +
            '<div class="btn-row mt-4">' +
            '<a class="btn btn-ghost" href="/result/disputes.html"><i class="ti ti-arrow-left" aria-hidden="true"></i>Về hàng đợi tranh chấp</a>' +
            '<a class="btn btn-ghost" href="/result/history.html?matchId=' + d.matchId + '">Xem lịch sử trận</a>' +
            '</div>';

        var forceForm = document.getElementById('force-form');
        if (forceForm) {
            var outcomeOf = function () { return forceForm.querySelector('[name="Outcome"]:checked').value; };
            forceForm.querySelectorAll('[name="Outcome"]').forEach(function (r) {
                r.addEventListener('change', function () {
                    forceForm.querySelectorAll('[data-outcome]').forEach(function (b) { b.hidden = b.dataset.outcome !== outcomeOf(); });
                });
            });
            // Phán quyết theo ván: đếm tỉ số + kiểm luật BoN (máy chủ kiểm lại).
            var ruledTally = function () {
                if (!perGame) return null;
                var need = Math.floor(d.bestOf / 2) + 1, list = [], a = 0, b = 0, err = null, gap = false;
                d.games.forEach(function (g) {
                    if (err) return;
                    var el = forceForm.querySelector('[name="rg-' + g.gameNo + '"]');
                    var v = el ? el.value : '';
                    if (!v) { gap = true; return; }
                    if (gap) { err = 'Ván ' + g.gameNo + ' có kết quả nhưng ván trước để trống.'; return; }
                    if (a >= need || b >= need) { err = 'Đã có đội thắng ' + need + ' ván trước ván ' + g.gameNo + ' — bỏ chọn ván ' + g.gameNo + '.'; return; }
                    list.push(v); if (v === 'A') a++; else b++;
                });
                if (!err && a < need && b < need) err = 'Bo' + d.bestOf + ' cần một đội thắng ' + need + ' ván.';
                var box = document.getElementById('rg-total');
                if (box) box.innerHTML = err ? '<span class="hint">' + Ui.escapeHtml(err) + '</span>'
                    : 'Tỉ số chung cuộc (hệ thống tự tính): <b>' + Ui.escapeHtml(d.teamAName) + ' ' + a + ' – ' + b + ' ' + Ui.escapeHtml(d.teamBName) + '</b>';
                forceForm.querySelector('[name="ScoreA"]').value = err ? '' : a;
                forceForm.querySelector('[name="ScoreB"]').value = err ? '' : b;
                return { list: list, err: err };
            };
            if (perGame) { forceForm.addEventListener('change', ruledTally); ruledTally(); }
            forceForm.addEventListener('submit', async function (e) {
                e.preventDefault();
                var flash = document.getElementById('flash');
                Ui.clearAlert(flash);
                Ui.clearFieldErrors(forceForm);
                var outcome = outcomeOf();
                var rt = outcome === 'SCORE' ? ruledTally() : null;
                if (rt && rt.err) { Ui.applyFieldErrors(forceForm, { GameWinners: rt.err }); return; }
                var a = parseInt(forceForm.querySelector('[name="ScoreA"]').value, 10);
                var b = parseInt(forceForm.querySelector('[name="ScoreB"]').value, 10);
                if (outcome === 'SCORE' && (isNaN(a) || isNaN(b) || a === b)) {
                    Ui.applyFieldErrors(forceForm, { ScoreA: isNaN(a) || isNaN(b) ? 'Nhập tỉ số của cả hai đội.' : 'Phải có đội thắng: hai tỉ số không được bằng nhau.' });
                    return;
                }
                // Phán quyết không sửa lại được: luôn xác nhận trước khi gửi (12/12: thêm cả trường hợp chốt tỉ số)
                if (String(forceForm.querySelector('[name="Reason"]').value || '').trim().length >= 10) {
                    var teamName = forceForm.querySelector('[name="CheatTeam"]').selectedOptions[0].text;
                    var ok = await window.etomsConfirm(outcome === 'CHEAT'
                        ? 'Tước quyền thi đấu của ' + teamName + '? Đội rời giải, các trận còn lại của đội bị xử thua; đối thủ trận này thắng và đi tiếp.'
                        : outcome === 'VOID'
                        ? 'Hủy kết quả trận, không đội nào thắng? Nhánh đấu sẽ dừng ở trận này cho tới khi Ban tổ chức xử thắng trắng hoặc cho đấu lại.'
                        : 'Chốt tỉ số ' + d.teamAName + ' ' + a + ' – ' + b + ' ' + d.teamBName + '? Đội thắng sẽ vào trận sau của nhánh đấu.',
                        { title: 'Xác nhận phán quyết', okText: 'Ghi nhận' });
                    if (!ok) return;
                }
                try {
                    var res = await Api.post('/api/disputes/' + disputeId + '/force-update', {
                        ScoreA: outcome === 'SCORE' ? a : 0,
                        ScoreB: outcome === 'SCORE' ? b : 0,
                        IsVoid: outcome === 'VOID',
                        DisqualifyTeamId: outcome === 'CHEAT' ? parseInt(forceForm.querySelector('[name="CheatTeam"]').value, 10) : null,
                        GameWinners: rt ? rt.list.join(',') : null,
                        Reason: forceForm.querySelector('[name="Reason"]').value
                    });
                    Ui.setFlash(res.message, 'success');
                    location.reload();
                } catch (err) {
                    Ui.applyFieldErrors(forceForm, err.fieldErrors);
                    Ui.showAlert(document.getElementById('flash'), 'danger', err.message);
                }
            });
        }

        var appealForm = document.getElementById('appeal-decision-form');
        if (appealForm) {
            appealForm.querySelectorAll('[data-upheld]').forEach(function (btn) {
                btn.addEventListener('click', async function () {
                    var flash = document.getElementById('flash');
                    Ui.clearAlert(flash);
                    Ui.clearFieldErrors(appealForm);
                    var newScoreA = appealForm.querySelector('[name="NewScoreA"]').value;
                    var newScoreB = appealForm.querySelector('[name="NewScoreB"]').value;
                    // Chấp nhận khiếu nại = đổi kết quả: cần tỉ số mới của cả hai đội và phải có đội thắng (máy chủ cũng kiểm).
                    if (btn.dataset.upheld === 'true' && (!newScoreA || !newScoreB || parseInt(newScoreA, 10) === parseInt(newScoreB, 10))) {
                        Ui.applyFieldErrors(appealForm, { NewScoreA: !newScoreA || !newScoreB ? 'Chấp nhận khiếu nại thì phải nhập tỉ số mới.' : 'Phải có đội thắng: hai tỉ số không được bằng nhau.' });
                        return;
                    }
                    try {
                        var res = await Api.post('/api/disputes/' + disputeId + '/appeal/decision', {
                            Upheld: btn.dataset.upheld === 'true',
                            OutcomeNote: appealForm.querySelector('[name="OutcomeNote"]').value,
                            NewScoreA: newScoreA ? parseInt(newScoreA, 10) : null,
                            NewScoreB: newScoreB ? parseInt(newScoreB, 10) : null
                        });
                        Ui.setFlash(res.message, 'success');
                        location.reload();
                    } catch (err) {
                        Ui.applyFieldErrors(appealForm, err.fieldErrors);
                        Ui.showAlert(flash, 'danger', err.message);
                    }
                });
            });
        }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        Ui.consumeFlash(document.getElementById('flash'));
        disputeId = Ui.qsInt('id');
        var root = document.getElementById('dispute-root');
        if (!disputeId) { root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Thiếu mã tranh chấp</h3></div></div>'; return; }
        var me = await Ui.requireAuth();
        if (!me) return;
        // quiet: làm mới ngầm khi dữ liệu đổi ở nơi khác (thời gian thực 04/12) — lỗi thoáng qua thì giữ nội dung đang hiện.
        async function load(quiet) {
            try {
                var d = await Api.get('/api/disputes/' + disputeId);
                render(d);
            } catch (err) {
                if (quiet && err.status !== 403 && err.status !== 404) return;
                if (err.status === 403) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Bạn không phải Trọng tài/Ban tổ chức của tranh chấp này</h3></div></div>';
                else if (err.status === 404) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không tìm thấy tranh chấp</h3></div></div>';
                else root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Có lỗi xảy ra</h3><p>' + Ui.escapeHtml(err.message) + '</p></div></div>';
            }
        }
        await load();
        if (window.EtomsLive) EtomsLive.watch(null, function () { return load(true); }, { guard: '#dispute-root' });
    });
})();
