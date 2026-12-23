(function () {
    var tournamentId = null;

    function groupByPreserveOrder(arr, keyFn) {
        var order = [], map = {};
        arr.forEach(function (item) {
            var k = keyFn(item);
            if (!map[k]) { map[k] = []; order.push(k); }
            map[k].push(item);
        });
        return order.map(function (k) { return { key: k, items: map[k] }; });
    }

    // Cùng tên thể thức với các trang khác (trước 23/12 giải Vòng bảng rồi loại trực tiếp bị ghi "Loại trực tiếp").
    var FORMAT_LABEL = { SINGLE_ELIMINATION: 'Loại trực tiếp', DOUBLE_ELIMINATION: 'Loại kép', ROUND_ROBIN: 'Vòng tròn', HYBRID: 'Vòng bảng rồi loại trực tiếp' };
    function formatLabel(fmt) { return FORMAT_LABEL[fmt] || 'Loại trực tiếp'; }

    function manualRowHtml(t, idx) {
        return '<div class="manual-row d-flex align-items-center gap-2" data-team="' + t.teamId + '" style="background:var(--panel-2);border-radius:10px;padding:9px 12px">' +
            '<span style="font-weight:800;color:var(--cyan);width:22px">' + (idx + 1) + '</span>' +
            '<span class="flex-grow-1">' + Ui.escapeHtml(t.name) + ' [' + Ui.escapeHtml(t.tag) + ']</span>' +
            '<span class="elo-chip" title="' + Ui.escapeHtml(t.tierLabel || '') + '">Elo ' + Number(t.elo) + '</span>' +
            '<button type="button" class="btn btn-ghost" style="padding:4px 9px" data-move="-1">▲</button>' +
            '<button type="button" class="btn btn-ghost" style="padding:4px 9px" data-move="1">▼</button>' +
            '</div>';
    }

    function wireManualList(container) {
        container.querySelectorAll('[data-move]').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var row = btn.closest('.manual-row');
                var list = document.getElementById('manualList');
                var rows = Array.from(list.children);
                var idx = rows.indexOf(row);
                var dir = parseInt(btn.dataset.move, 10);
                var swapWith = idx + dir;
                if (swapWith < 0 || swapWith >= rows.length) return;
                if (dir < 0) list.insertBefore(row, rows[swapWith]);
                else list.insertBefore(rows[swapWith], row);
                renumber();
            });
        });
    }

    function renumber() {
        document.querySelectorAll('#manualList .manual-row').forEach(function (r, i) {
            r.querySelector('span').textContent = (i + 1);
        });
    }

    // 19/12: bảng Elo các đội đã duyệt — đúng số liệu hệ thống dùng khi "Bốc thăm ngẫu nhiên" (bốc trong từng bậc Elo).
    function eloPanelHtml(teams) {
        if (!teams.length) return '';
        var allNew = teams.every(function (t) { return !t.matchesPlayed; }) || teams.every(function (t) { return t.elo === teams[0].elo; });
        var rows = teams.slice().sort(function (a, b) { return b.elo - a.elo || a.seedRank - b.seedRank; }).map(function (t, i) {
            return '<tr><td>' + (i + 1) + '</td><td>' + Ui.escapeHtml(t.name) + ' <span class="text-muted-2">[' + Ui.escapeHtml(t.tag) + ']</span></td>' +
                '<td><span class="tier-chip tier-' + (allNew ? 'none' : Number(t.tier)) + '">' + Ui.escapeHtml(t.tierLabel) + '</span></td>' +
                '<td class="text-end"><b>' + Number(t.elo) + '</b></td><td class="text-end">' + Number(t.matchesPlayed) + '</td></tr>';
        }).join('');
        return '<details class="elo-panel" id="eloPanel" open><summary>Elo các đội đã duyệt (' + teams.length + ')</summary>' +
            '<p class="hint">' + (allNew ? 'Các đội đang bằng Elo (chưa có trận nào được tính) nên chưa chia bậc: bốc thăm là ngẫu nhiên hoàn toàn.'
                : 'Bốc thăm ngẫu nhiên trong từng bậc theo Elo: vòng đầu Kim cương gặp Bạc, Bạch kim gặp Vàng; hai đội Kim cương gặp nhau muộn nhất.') +
            ' Elo tính từ các trận đã có kết quả của cùng tựa game (khởi điểm 1000).</p>' +
            '<div class="table-wrap"><table class="table-etoms elo-table"><thead><tr><th>#</th><th>Đội</th><th>Bậc</th><th class="text-end">Elo</th><th class="text-end">Trận</th></tr></thead>' +
            '<tbody>' + rows + '</tbody></table></div></details>';
    }

    function generateFormHtml(tree, teams) {
        var manualRows = teams.map(function (t, i) { return manualRowHtml(t, i); }).join('');
        // Còn nhận đăng ký thì chưa sinh nhánh (UC-20: đóng đăng ký rồi mới sinh) — máy chủ cũng chặn.
        var stillOpen = !!tree.registrationStillOpen;
        var closeAt = tree.regCloseAt ? Ui.fmtDateTime(tree.regCloseAt) : '';
        // Luật 23/11: cần HƠN MỘT NỬA số suất được duyệt (máy chủ cũng chặn).
        var minTeams = tree.minTeams || 2;
        var shortOfTeams = tree.approvedTeamCount < minTeams;
        var disabled = (shortOfTeams || stillOpen) ? 'disabled' : '';
        var warn = stillOpen
            ? '<div class="hint" style="color:var(--warn);margin-top:8px">Giải còn nhận đăng ký đến ' + Ui.escapeHtml(closeAt) + '. Sinh nhánh sau khi đóng đăng ký để danh sách đội đã chốt.</div>'
            : shortOfTeams ? '<div class="hint" style="color:var(--warn);margin-top:8px">Cần ít nhất ' + minTeams + ' đội đã duyệt (hơn một nửa trong ' + Number(tree.maxTeams) +
                ' suất) để sinh nhánh đấu — hiện có ' + Number(tree.approvedTeamCount) + ' đội. Hãy gia hạn đăng ký hoặc hủy giải.</div>' : '';

        return '<div class="card-etoms form-narrow" style="margin-bottom:28px"><div class="body">' +
            '<div class="section-title mt-0">' + (tree.hasBracket ? 'Sinh lại nhánh đấu' : 'Sinh nhánh đấu') + '</div>' +
            '<div class="section-sub">' + tree.approvedTeamCount + ' đội đã duyệt. ' + (tree.hasBracket ? 'Sinh lại sẽ xóa cây hiện tại và dựng lại.' : 'Chọn cách xếp hạt giống rồi sinh nhánh.') + '</div>' +
            '<form id="generate-form" style="margin-top:14px">' +
            '<div class="field"><label>Cách xếp hạt giống</label>' +
            '<select name="seedingMethod" class="select" id="seedingMethod">' +
            '<option value="RANDOM_DRAW">Bốc thăm ngẫu nhiên</option>' +
            '<option value="BY_RANKING">Theo thứ tự duyệt đơn</option>' +
            '<option value="MANUAL">Thủ công (sắp xếp tay)</option>' +
            '</select></div>' +
            eloPanelHtml(teams) +
            '<div id="manualBox" style="display:none">' +
            '<div class="hint mb-2">Dùng nút ▲▼ để sắp xếp thứ tự hạt giống (1 = hạt giống cao nhất).</div>' +
            '<div id="manualList" class="d-grid gap-2 mb-3">' + manualRows + '</div></div>' +
            '<div class="btn-row"><button type="submit" class="btn btn-primary" ' + disabled + '>' + (tree.hasBracket ? 'Sinh lại nhánh đấu' : 'Sinh nhánh đấu') + '</button></div>' +
            warn +
            '</form></div></div>' +
            (tree.hasBracket ? '<button type="button" class="btn btn-ghost" style="color:var(--gold);margin-bottom:28px" id="lock-btn">🔒 Khóa nhánh đấu</button>' : '');
    }

    function bracketContentHtml(tree) {
        if (!tree.hasBracket) {
            return '<div class="card-etoms"><div class="empty"><h3>Chưa có nhánh đấu</h3><p>Sinh nhánh đấu ở trên để bắt đầu.</p></div></div>';
        }
        var knockout = tree.matches.filter(function (m) { return m.stageType === 'KNOCKOUT'; });
        var groupMatches = tree.matches.filter(function (m) { return m.stageType === 'GROUP'; })
            .slice().sort(function (a, b) {
                return (a.groupLabel || '').localeCompare(b.groupLabel || '') || a.roundNo - b.roundNo || a.positionInRound - b.positionInRound;
            });
        var groups = groupByPreserveOrder(groupMatches, function (m) { return m.roundLabel; });

        var html = '';
        if (tree.format === 'DOUBLE_ELIMINATION' && knockout.length > 0) {
            // BRK-05 Loại kép: nhánh thắng vẽ dạng cây; nhánh thua + chung kết tổng xếp theo cột vòng.
            html += '<div class="section-sub">Sơ đồ tóm tắt; xem bản tương tác ở tab “Nhánh đấu”. Thua 2 trận mới bị loại: đội thua ở nhánh thắng rơi xuống nhánh thua.</div>' +
                '<div class="section-title mt-0">Nhánh thắng</div><div id="de-winners"></div>' +
                '<div class="section-title" style="margin-top:26px">Nhánh thua</div><div id="de-losers"></div>' +
                '<div class="section-title" style="margin-top:26px">Chung kết tổng</div><div id="de-grand"></div>';
            return html;
        }
        if (knockout.length > 0) {
            html += '<div class="section-title mt-0">Sơ đồ nhánh đấu</div>' +
                '<div class="section-sub">Sơ đồ tóm tắt; xem bản tương tác ở tab “Nhánh đấu”.</div>' +
                '<div id="knockout-tree"></div>';
        }
        if (groupMatches.length > 0) {
            html += '<div class="section-title" style="' + (knockout.length > 0 ? 'margin-top:30px' : 'margin-top:0') + '">Lịch vòng bảng</div>' +
                '<div class="section-sub">Danh sách theo bảng/vòng (thể thức vòng tròn không vẽ dạng cây).</div>';
            groups.forEach(function (g) {
                html += '<div class="section-title" style="font-size:1.05rem;margin-top:22px">' + Ui.escapeHtml(g.key) + '</div><div class="d-grid gap-2">';
                g.items.forEach(function (m) {
                    var aColor = (m.winnerTeamId === m.teamAId && m.winnerTeamId != null) ? 'color:var(--cyan)' : '';
                    var bColor = (m.winnerTeamId === m.teamBId && m.winnerTeamId != null) ? 'color:var(--cyan)' : '';
                    var right;
                    if (m.winnerTeamId != null) right = '<span class="badge badge-active">Thắng: ' + Ui.escapeHtml(m.winnerTeamName) + '</span>';
                    else if (m.isReadyToPick && m.matchId != null) right = '<a class="btn btn-ghost" style="padding:7px 12px" href="/result/evidence.html?matchId=' + m.matchId + '">Xem/Báo cáo kết quả</a>';
                    else right = '<span class="badge badge-soft">Chờ đủ 2 đội</span>';

                    html += '<div class="card-etoms"><div class="body d-flex flex-wrap align-items-center gap-3" style="padding:14px 18px">' +
                        '<div class="d-flex align-items-center gap-2" style="flex:1;min-width:220px">' +
                        '<span style="font-weight:700;' + aColor + '">' + Ui.escapeHtml(m.teamAName || '— chờ xác định —') + '</span>' +
                        '<span class="text-muted-2">vs</span>' +
                        '<span style="font-weight:700;' + bColor + '">' + Ui.escapeHtml(m.teamBName || '— chờ xác định —') + '</span></div>' +
                        right + '</div></div>';
                });
                html += '</div>';
            });
        }
        return html;
    }

    // Nhánh thua có vòng 1-1 (không gộp đôi như cây loại trực tiếp) nên xếp mỗi vòng một cột.
    function renderRoundColumns(container, matches) {
        if (!container) return;
        var byRound = {};
        matches.forEach(function (m) { (byRound[m.roundNo] = byRound[m.roundNo] || []).push(m); });
        var rounds = Object.keys(byRound).map(Number).sort(function (a, b) { return a - b; });
        if (!rounds.length) { container.innerHTML = '<div class="hint">Không có trận.</div>'; return; }
        var name = function (m, side) {
            var id = side === 'A' ? m.teamAId : m.teamBId, nm = side === 'A' ? m.teamAName : m.teamBName;
            var win = m.winnerTeamId != null && m.winnerTeamId === id;
            return '<div class="bn' + (win ? ' win' : '') + '">' + Ui.escapeHtml(nm || 'Chờ xác định') + '</div>';
        };
        container.innerHTML = '<div class="de-cols">' + rounds.map(function (r) {
            var list = byRound[r].slice().sort(function (a, b) { return a.positionInRound - b.positionInRound; });
            // Tiêu đề khối đã ghi "Nhánh thua" nên cột chỉ cần "Vòng 2", "Chung kết nhánh thua"...
            var title = (list[0].roundLabel || ('Vòng ' + r)).replace(/ · Trận \d+$/, '').replace(/^Nhánh (thắng|thua) · /, '');
            return '<div class="de-col"><div class="de-col-title">' + Ui.escapeHtml(title) + '</div>' + list.map(function (m) {
                var link = m.isReadyToPick && m.matchId != null
                    ? '<a class="badge badge-soft mt-1" style="text-decoration:none" href="/result/evidence.html?matchId=' + m.matchId + '">Xem/Báo cáo kết quả →</a>' : '';
                return '<div class="bracket-card">' + name(m, 'A') + name(m, 'B') + link + '</div>';
            }).join('') + '</div>';
        }).join('') + '</div>';
    }

    // Hàng nút trên cùng: việc BTC làm tiếp theo tùy trạng thái nhánh (chưa khóa: đổi chỗ đội; đã khóa: xếp lịch).
    function toolbarHtml(tree) {
        return '<div class="btn-row mb-4">' +
            // Tiêu chí phân định khi bằng điểm (BRK-07) chỉ dùng cho bảng điểm: vòng tròn / vòng bảng.
            (tree.format === 'ROUND_ROBIN' || tree.format === 'HYBRID'
                ? '<a class="btn btn-ghost" href="/bracket/tiebreaker.html?id=' + tree.tournamentId + '">Tiêu chí phân định (khi bằng điểm)</a>' : '') +
            (tree.hasBracket && !tree.isLocked ? '<a class="btn btn-primary" href="/tournament/bracket.html?id=' + tree.tournamentId + '">Đổi chỗ đội (kéo thả trên sơ đồ)</a>' : '') +
            (tree.isLocked ? '<a class="btn btn-primary" href="/tournament/schedule.html?id=' + tree.tournamentId + '">Tiếp theo: Xếp lịch thi đấu →</a>' : '') +
            (tree.canUnlock ? '<button type="button" class="btn btn-ghost" id="unlock-btn">Mở khóa nhánh</button>' : '') +
            '</div>';
    }

    // Vẽ sơ đồ vào các khung bracketContentHtml vừa tạo: cây loại trực tiếp, hoặc Loại kép (cây nhánh thắng + cột nhánh thua / chung kết tổng).
    function drawBracketPictures(tree) {
        var inStage = function (no) { return tree.matches.filter(function (m) { return m.stageType === 'KNOCKOUT' && m.stageNo === no; }); };
        var knockoutRoot = document.getElementById('knockout-tree');
        if (knockoutRoot) renderBracketTree(knockoutRoot, tree.matches.filter(function (m) { return m.stageType === 'KNOCKOUT'; }));
        var deWinners = document.getElementById('de-winners');
        if (deWinners) {
            renderBracketTree(deWinners, inStage(1));
            renderRoundColumns(document.getElementById('de-losers'), inStage(2));
            renderRoundColumns(document.getElementById('de-grand'), inStage(3));
        }
    }

    function render(tree, teams) {
        // Tiêu đề cố định trong HTML (menu của giải chèn ngay dưới) — chỉ điền chữ.
        document.getElementById('page-title').textContent = tree.tournamentName;
        document.getElementById('page-sub').innerHTML = Ui.escapeHtml(formatLabel(tree.format) + ' · ' + tree.approvedTeamCount + ' đội đã duyệt') +
            (tree.isLocked ? '<span class="badge" style="background:var(--danger-bg);color:var(--danger-ink);margin-left:8px">Đã khóa ' +
                (tree.lockedAt ? Ui.escapeHtml(Ui.fmtDateTime(tree.lockedAt)) : '') + '</span>' : '');

        document.getElementById('manage-root').innerHTML = toolbarHtml(tree) + (!tree.isLocked ? generateFormHtml(tree, teams) : '') + bracketContentHtml(tree);
        drawBracketPictures(tree);
        if (document.getElementById('manualList')) wireManualList(document.getElementById('manualList'));
    }

    // ===== Thao tác (một bộ nghe trên khung trang, gắn một lần) =====

    function onSeedingChange(e) {
        if (e.target.id !== 'seedingMethod') return;
        document.getElementById('manualBox').style.display = e.target.value === 'MANUAL' ? 'block' : 'none';
        var ep = document.getElementById('eloPanel'); if (ep) ep.open = e.target.value === 'RANDOM_DRAW';
    }

    async function onGenerate(e) {
        if (e.target.id !== 'generate-form') return;
        e.preventDefault();
        var method = document.getElementById('seedingMethod').value;
        var manualOrder = method === 'MANUAL'
            ? Array.from(document.querySelectorAll('#manualList .manual-row')).map(function (r) { return parseInt(r.dataset.team, 10); })
            : null;
        await runOnce(e.target.querySelector('button[type=submit]'), 'Đang sinh nhánh…',
            function () { return Api.post('/api/tournaments/' + tournamentId + '/bracket/generate', { SeedingMethod: method, ManualOrder: manualOrder }); });
    }

    async function onLockButtons(e) {
        var btn = e.target.closest('#lock-btn, #unlock-btn');
        if (!btn) return;
        var lock = btn.id === 'lock-btn';
        var ok = await window.etomsConfirm(lock
            ? 'Khóa nhánh đấu? Sau khi khóa, khách xem được nhánh, đội hình các đội bị khóa và cổng đăng ký đóng. Vẫn mở khóa lại được nếu chưa có trận nào bắt đầu.'
            : 'Mở khóa nhánh đấu? Khách sẽ không xem được nhánh cho tới khi khóa lại.');
        if (!ok) return;
        await runOnce(btn, lock ? 'Đang khóa…' : 'Đang mở khóa…',
            function () { return Api.post('/api/tournaments/' + tournamentId + '/bracket/' + (lock ? 'lock' : 'unlock')); });
    }

    // Khóa nút suốt lúc gửi + tải lại cây (bấm liên tục không gửi thêm yêu cầu). Thành công thì load() vẽ lại
    // cả khu vực nên nút mới tự mở; lỗi thì mở lại nút cũ để thử lại.
    async function runOnce(btn, busyText, call) {
        if (!btn || btn.dataset.busy === '1') return;
        var oldText = btn.textContent;
        btn.dataset.busy = '1'; btn.disabled = true; btn.textContent = busyText;
        var flash = document.getElementById('flash');
        try {
            var res = await call();
            Ui.showAlert(flash, 'success', res.message);
            await load();
        } catch (err) {
            Ui.showAlert(flash, 'danger', err.message);
        } finally {
            if (btn.isConnected) { btn.dataset.busy = ''; btn.disabled = false; btn.textContent = oldText; }
        }
    }

    async function load() {
        var root = document.getElementById('manage-root');
        try {
            // approved-teams chỉ trả cho Ban tổ chức của giải (403 với người khác) — dùng luôn để kiểm quyền,
            // vì dữ liệu nhánh (/bracket) là công khai.
            var results = await Promise.all([
                Api.get('/api/tournaments/' + tournamentId + '/bracket'),
                Api.get('/api/tournaments/' + tournamentId + '/bracket/approved-teams')
            ]);
            render(results[0], results[1]);
        } catch (err) {
            if (err.status === 403) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Bạn không phải ban tổ chức giải này</h3></div></div>';
            else if (err.status === 404) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không tìm thấy giải đấu</h3></div></div>';
            else root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Có lỗi xảy ra</h3><p>' + Ui.escapeHtml(err.message) + '</p></div></div>';
        }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        tournamentId = Ui.qsInt('id');
        if (!tournamentId) { document.getElementById('manage-root').innerHTML = '<div class="card-etoms"><div class="empty"><h3>Thiếu mã giải</h3></div></div>'; return; }
        var me = await Ui.requireAuth();
        if (!me) return;
        var root = document.getElementById('manage-root');
        root.addEventListener('change', onSeedingChange);
        root.addEventListener('submit', onGenerate);
        root.addEventListener('click', onLockButtons);
        await load();
        // Thời gian thực: đội được duyệt / rút, trận có kết quả… thì tự vẽ lại. Đang chọn cách xếp hạt giống / sắp tay thì chờ.
        if (window.EtomsLive) EtomsLive.watch(null, load, { guard: '#manage-root' });
    });
})();
