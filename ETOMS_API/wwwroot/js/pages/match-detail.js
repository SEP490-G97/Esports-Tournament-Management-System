// Trang trận đấu (/match/detail.html?id=) — luồng 5 "Ngày thi đấu", và là cửa vào luồng 6 (báo cáo tỉ số, tranh chấp).
// Mỗi người chỉ thấy phần của mình (máy chủ trả canManage / myCaptainTeamId, trang chỉ ẩn/hiện theo đó):
//  - khách: bảng tỉ số, kết quả trận;
//  - đội trưởng: điểm danh, xem mã phòng, xin thay người, phòng chờ, xin bỏ cuộc;
//  - trọng tài / Ban tổ chức: điểm danh hộ, nhập mã phòng, duyệt thay người, xử thắng trắng / đấu lại / hủy / tước quyền.
// Bố cục file: 1. trạng thái & tải dữ liệu   2. vẽ từng khối   3. thao tác (một bộ nghe chung trên #match-root)   4. khởi động.
(function () {
    // ===== 1. Trạng thái & tải dữ liệu =====
    var matchId = null;
    var detail = null;          // dữ liệu trận vừa vẽ (thao tác cần mã đội của người xem)
    var root, flash;

    var STATUS_LABEL = {
        PENDING: 'Chờ điểm danh', READY: 'Sẵn sàng', LIVE: 'Đang diễn ra',
        WAITING_REPORT: 'Chờ báo cáo tỉ số', DISPUTED: 'Đang tranh chấp',
        VERIFIED: 'Đã xác nhận', WALKOVER: 'Thắng trắng / Xử thua', CANCELLED: 'Đã hủy'
    };
    function statusLabel(s) { return STATUS_LABEL[s] || s; }

    var esc = function (s) { return Ui.escapeHtml(s == null ? '' : String(s)); };
    function api(path) { return '/api/matches/' + matchId + '/ops' + (path || ''); }
    // Giờ có thứ trong tuần cho bảng tỉ số / hạn báo cáo; giờ ngắn cho cửa sổ điểm danh. API trả giờ UTC không có Z.
    function fmtFull(iso) { var t = Ui.parseUtc(iso); return t ? t.toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', weekday: 'short', day: '2-digit', month: '2-digit', year: 'numeric' }) : ''; }
    function hm(d) { return d.toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit' }); }

    // Vẽ lại trang mà không mất chữ người dùng đang gõ: nhớ các ô đã sửa (khóa = id hoặc name), ô đang chọn và con trỏ,
    // vẽ lại xong thì trả về đúng chỗ. Ô không sửa gì thì lấy giá trị mới từ máy chủ.
    async function keepInputs(fn) {
        function keyOf(el) { return el.id ? '#' + el.id : (el.name ? '@' + el.name : null); }
        function find(k) { return root.querySelector(k.charAt(0) === '#' ? k : '[name="' + k.slice(1) + '"]'); }
        var saved = {}, focusKey = null, selStart = null, selEnd = null;
        root.querySelectorAll('input, textarea, select').forEach(function (el) {
            var k = keyOf(el);
            if (!k || el.type === 'hidden' || el.type === 'file') return;
            var dirty = el.type === 'checkbox' || el.type === 'radio' ? el.checked !== el.defaultChecked
                : el.tagName === 'SELECT' ? el.selectedIndex !== Math.max(0, [].findIndex.call(el.options, function (o) { return o.defaultSelected; }))
                : el.value !== el.defaultValue;
            if (dirty) saved[k] = { value: el.value, checked: el.checked };
        });
        var a = document.activeElement;
        if (a && root.contains(a) && keyOf(a)) {
            focusKey = keyOf(a);
            try { selStart = a.selectionStart; selEnd = a.selectionEnd; } catch (e) { }
        }
        await fn();
        Object.keys(saved).forEach(function (k) {
            var el = find(k);
            if (!el) return;
            if (el.type === 'checkbox' || el.type === 'radio') el.checked = saved[k].checked; else el.value = saved[k].value;
        });
        var f = focusKey && find(focusKey);
        if (f) {
            try { f.focus({ preventScroll: true }); } catch (e) { f.focus(); }
            try { if (selStart != null) f.setSelectionRange(selStart, selEnd); } catch (e) { }
        }
    }

    // 22/12: trước đây MỌI lỗi khi tải (mất kết nối máy chủ / cơ sở dữ liệu, 503…) đều vẽ "Không tìm thấy trận đấu",
    // và trang tự tải lại theo thời gian thực nên báo liên tục dù trận vẫn còn. Nay chỉ báo không tìm thấy khi máy chủ
    // trả 404; lỗi khác thì giữ nguyên trang đang có, hiện cảnh báo và tự thử lại sau 10 giây.
    var loaded = false, retryTimer = null, offlineShown = false;
    async function load() {
        var d;
        try { d = await Api.get(api()); }
        catch (e) {
            if (e && e.status === 404) {
                root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không tìm thấy trận đấu</h3></div></div>';
                return;
            }
            var msg = (e && e.message) || 'Không kết nối được máy chủ. Vui lòng thử lại.';
            if (!loaded) {
                root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Chưa tải được trận đấu</h3><p>'
                    + Ui.escapeHtml(msg) + ' Trang sẽ tự tải lại.</p></div></div>';
            } else {
                Ui.showAlert(flash, 'warning', msg + ' Thông tin trận đang hiển thị có thể chưa mới nhất, trang sẽ tự tải lại.');
            }
            offlineShown = true;
            if (!retryTimer) retryTimer = setTimeout(function () { retryTimer = null; keepInputs(load); }, 10000);
            return;
        }
        if (retryTimer) { clearTimeout(retryTimer); retryTimer = null; }
        if (offlineShown) { offlineShown = false; if (flash) flash.innerHTML = ''; }
        loaded = true;
        render(d);
    }

    // ===== 2. Vẽ từng khối =====

    // Phần đầu trang: bảng tỉ số hai đội (logo, tên, điểm danh), tỉ số chính thức hoặc giờ thi đấu ở giữa.
    function heroHtml(d) {
        var done = d.status === 'VERIFIED' || d.status === 'WALKOVER';
        function team(side) {
            var id = side === 'A' ? d.teamAId : d.teamBId;
            var name = side === 'A' ? d.teamAName : d.teamBName;
            var logo = Ui.safeUrl(side === 'A' ? d.teamALogoUrl : d.teamBLogoUrl);
            var tag = side === 'A' ? d.teamATag : d.teamBTag;
            var checked = side === 'A' ? d.teamACheckedIn : d.teamBCheckedIn;
            var win = d.winnerTeamId && d.winnerTeamId === id, lose = d.winnerTeamId && id && d.winnerTeamId !== id;
            var avatar = logo ? '<img src="' + esc(logo) + '" alt="" />' : '<span>' + esc((name || '?').trim().slice(0, 1).toUpperCase()) + '</span>';
            var pill = !id ? '<span class="mh-pill">Chờ đội thắng trận trước</span>'
                : d.doubleLoss ? '<span class="mh-pill">Xử thua</span>'
                : done || d.status === 'CANCELLED' ? (win ? '<span class="mh-pill win">Thắng</span>' : '')
                : d.status !== 'PENDING' && d.status !== 'READY' ? ''
                : checked ? '<span class="mh-pill ok">✓ Đã điểm danh</span>' : '<span class="mh-pill">Chưa điểm danh</span>';
            var inner = '<div class="mh-logo">' + avatar + '</div><div class="mh-name">' + esc(name) + '</div>' +
                (tag ? '<div class="mh-tag">' + esc(tag) + '</div>' : '') + pill;
            return id ? '<a class="mh-team' + (win ? ' is-win' : '') + (lose ? ' is-lose' : '') + '" href="/team/details.html?id=' + Number(id) + '">' + inner + '</a>'
                : '<div class="mh-team is-tbd">' + inner + '</div>';
        }
        var center = done
            ? '<div class="mh-score"><span class="' + (d.winnerTeamId === d.teamAId ? 'w' : '') + '">' + (d.scoreA ?? '–') + '</span><i>:</i><span class="' + (d.winnerTeamId === d.teamBId ? 'w' : '') + '">' + (d.scoreB ?? '–') + '</span></div>' +
              '<div class="mh-state">' + (d.status === 'WALKOVER' ? 'Thắng trắng' : 'Kết thúc') + '</div>'
            : '<div class="mh-vs">VS</div><div class="mh-state' + (d.status === 'LIVE' ? ' live' : '') + '">' +
              esc(!d.scheduledAt && d.status === 'PENDING' ? 'Chưa xếp lịch' : statusLabel(d.status)) + '</div>' +
              (d.scheduledAt ? '<div class="mh-time">' + esc(fmtFull(d.scheduledAt)) + '</div>' : '');
        var meta = ['BO' + Number(d.bestOf)];
        if (d.gameTitle) meta.unshift(esc(d.gameTitle));
        if (d.refereeName) meta.push('Trọng tài: ' + esc(d.refereeName));
        return '<section class="match-hero">' +
            '<a class="mh-tournament" href="/bracket/view.html?id=' + Number(d.tournamentId) + '">← ' + esc(d.tournamentName || 'Về giải đấu') + '</a>' +
            '<h1 class="visually-hidden">' + esc(d.teamAName) + ' đấu với ' + esc(d.teamBName) + '</h1>' +
            '<div class="mh-board">' + team('A') + '<div class="mh-center">' + center + '</div>' + team('B') + '</div>' +
            '<div class="mh-meta">' + meta.map(function (m) { return '<span>' + m + '</span>'; }).join('') + '</div>' +
            stepsHtml(d) + '</section>';
    }

    // Tiến trình trận: Lên lịch → Điểm danh → Thi đấu → Xác nhận kết quả.
    function stepsHtml(d) {
        if (d.status === 'CANCELLED') return '<div class="mh-cancelled">' + (d.awaitingDecision ? 'Kết quả bị hủy sau tranh chấp — chờ Ban tổ chức xử lý.'
            : d.doubleLoss ? 'Trận đã bị hủy — cả hai đội bị xử thua.' : 'Trận đã bị hủy.') + '</div>';
        var both = d.teamAId && d.teamBId;
        var stage = !both ? 0
            : d.status === 'PENDING' ? (d.scheduledAt ? 1 : 0)
            : d.status === 'READY' || d.status === 'LIVE' ? 2
            : d.status === 'WAITING_REPORT' || d.status === 'DISPUTED' ? 3 : 4;
        var steps = ['Xếp lịch', 'Điểm danh', 'Thi đấu', 'Xác nhận kết quả'];
        return '<ol class="mh-steps">' + steps.map(function (s, i) {
            var cls = i < stage ? 'done' : i === stage ? (d.status === 'DISPUTED' && i === 3 ? 'warn' : 'now') : '';
            return '<li class="' + cls + '"><span class="dot"></span>' + s + '</li>';
        }).join('') + '</ol>';
    }

    // Khối kết quả viết cho người dùng cuối: mỗi vai trò chỉ thấy điều cần biết và nút việc của mình.
    // (Tỉ số chính thức chỉ vào qua 2 báo cáo của 2 đội trưởng hoặc phán quyết tranh chấp — LI-01.)
    function resultCardHtml(d) {
        var done = d.status === 'VERIFIED' || d.status === 'WALKOVER';
        var open = ['PENDING', 'READY', 'LIVE', 'WAITING_REPORT'].indexOf(d.status) >= 0;
        var bothTeams = d.teamAId && d.teamBId;
        var mine = d.myCaptainTeamId, myReported = mine && (mine === d.teamAId ? d.teamAReported : d.teamBReported);
        var icon = '', title = '', text = '', actions = '';
        if (done) {
            var winner = d.winnerTeamId === d.teamAId ? d.teamAName : d.teamBName;
            icon = '🏆'; title = winner + ' thắng' + (d.status === 'WALKOVER' ? ' (thắng trắng)' : ' ' + (d.scoreA ?? '–') + ' – ' + (d.scoreB ?? '–'));
            text = (d.hasRuling ? 'Kết quả theo phán quyết của trọng tài sau tranh chấp. ' : 'Kết quả đã được xác nhận. ') + esc(winner) + ' đi tiếp vào trận sau của nhánh đấu.';
            actions = (d.hasRuling ? '<a class="btn btn-primary" href="/result/history.html?matchId=' + d.matchId + '">Xem phán quyết</a>' : '') +
                '<a class="btn btn-ghost" href="/bracket/view.html?id=' + Number(d.tournamentId) + '">Xem nhánh đấu</a>';
        } else if (d.status === 'CANCELLED' && d.awaitingDecision) {
            // Kết quả bị hủy sau phán quyết tranh chấp: nhánh dừng ở trận này cho tới khi BTC xử thắng / tước quyền / cho đấu lại.
            icon = '⚖️'; title = 'Kết quả trận đã bị hủy sau tranh chấp';
            text = d.canManage ? 'Nhánh đấu đang dừng ở trận này. Hãy xử thắng trắng cho đội không vi phạm, tước quyền thi đấu của đội vi phạm, hủy trận (xử thua cả hai đội) hoặc cho hai đội đấu lại — dùng các nút ở mục Công cụ trọng tài & Ban tổ chức bên dưới.'
                : 'Ban tổ chức đang xử lý kết quả trận này. Đội đi tiếp sẽ được cập nhật vào nhánh đấu ngay khi có quyết định.';
            actions = '<a class="btn btn-ghost" href="/result/history.html?matchId=' + d.matchId + '">Xem phán quyết</a>';
        } else if (d.doubleLoss) {
            icon = '⛔'; title = 'Trận đã hủy — cả hai đội bị xử thua';
            text = 'Không đội nào đi tiếp từ trận này. Ở vòng loại trực tiếp, đối thủ của trận sau được xử thắng trắng; ở vòng bảng, mỗi đội tính một trận thua.';
            actions = '<a class="btn btn-ghost" href="/bracket/view.html?id=' + Number(d.tournamentId) + '">Xem nhánh đấu</a>';
        } else if (d.status === 'CANCELLED') {
            icon = '⛔'; title = 'Trận đã hủy'; text = 'Trận này không diễn ra. Xem nhánh đấu để biết lịch các trận còn lại.';
        } else if (!bothTeams) {
            icon = '⏳'; title = 'Đang chờ xác định đối thủ'; text = 'Đội thắng ở trận trước sẽ tự vào trận này khi có kết quả.';
        } else if (d.openDisputeId) {
            icon = '⚖️'; title = 'Kết quả đang được xem xét';
            text = d.canManage ? 'Báo cáo tỉ số của hai đội không khớp. Hãy xem bằng chứng và ra phán quyết; đội thắng sẽ tự vào vòng sau.'
                : 'Hai đội báo cáo tỉ số chưa khớp nhau, trọng tài đang xem bằng chứng. Kết quả sẽ cập nhật ngay khi có phán quyết.';
            actions = (d.canManage ? '<a class="btn btn-primary" href="/result/dispute.html?id=' + d.openDisputeId + '">Xử lý tranh chấp</a>' : '') +
                (mine ? '<a class="btn btn-ghost" href="/result/evidence.html?matchId=' + d.matchId + '">Bổ sung bằng chứng</a>' : '') +
                '<a class="btn btn-ghost" href="/result/history.html?matchId=' + d.matchId + '">Xem diễn biến tranh chấp</a>';
        } else if (d.status === 'PENDING' || (d.status === 'READY' && d.scheduledAt && Ui.parseUtc(d.scheduledAt) > new Date())) {
            // Góp ý 29/11: chưa điểm danh / chưa tới giờ thi đấu thì chưa báo cáo tỉ số (máy chủ cũng chặn).
            icon = '⏳';
            title = d.status === 'PENDING' ? 'Chờ hai đội điểm danh' : 'Đã điểm danh — chờ tới giờ thi đấu';
            text = d.status === 'PENDING'
                ? 'Báo cáo tỉ số chỉ mở sau khi cả hai đội điểm danh xong và trận diễn ra.'
                : 'Trận bắt đầu lúc ' + fmtFull(d.scheduledAt) + '. Đấu xong, đội trưởng mới báo cáo tỉ số.';
        } else if (open) {
            var deadline = d.reportDeadlineAt ? fmtFull(d.reportDeadlineAt) : '';
            if (mine && !myReported && d.reportWaitReason) {
                // Góp ý 09/12: trọng tài nhập xong tỉ số các ván thì nút "Báo cáo tỉ số" mới hiện (trang tự cập nhật).
                icon = '⏳'; title = 'Chờ trọng tài nhập xong tỉ số';
                text = d.reportWaitReason + (deadline ? ' Hạn báo cáo: ' + deadline + '.' : '');
            } else if (mine) {
                icon = myReported ? '✅' : '📝';
                title = myReported ? 'Đội bạn đã báo cáo tỉ số' : 'Báo cáo tỉ số sau khi đấu xong';
                text = myReported ? 'Đang chờ đội bạn kia báo cáo. Hai bên khớp nhau là kết quả được xác nhận ngay.'
                    : 'Đấu xong, đội trưởng gửi tỉ số kèm ảnh kết quả. Đội bạn kia không xem được tỉ số bạn khai; hai bên khớp nhau là kết quả được xác nhận ngay.';
                if (deadline) text += ' Hạn báo cáo: ' + deadline + '.';
                actions = '<a class="btn btn-primary" href="/result/submit.html?matchId=' + d.matchId + '">' + (myReported ? 'Xem báo cáo đã gửi' : 'Báo cáo tỉ số') + '</a>';
            } else if (d.canManage) {
                icon = '📋'; title = 'Chờ hai đội báo cáo tỉ số';
                text = (d.reportWaitReason ? 'Nhập xong tỉ số các ván ở mục Tỉ số trực tiếp thì hai đội trưởng mới báo cáo được. ' : '') +
                    'Kết quả tự xác nhận khi báo cáo của hai đội khớp nhau; không khớp hoặc quá hạn thì chuyển thành tranh chấp để bạn phán quyết.' + (deadline ? ' Hạn báo cáo: ' + deadline + '.' : '');
                actions = '<a class="btn btn-ghost" href="/result/submit.html?matchId=' + d.matchId + '">Xem tình trạng báo cáo</a>';
            } else {
                icon = '🎮'; title = d.status === 'LIVE' ? 'Trận đang diễn ra' : 'Trận chưa có kết quả';
                text = 'Kết quả chính thức sẽ hiện ở đây sau khi trận kết thúc và hai đội xác nhận tỉ số.';
            }
        }
        var reports = (open && bothTeams && !d.openDisputeId && (mine || d.canManage))
            ? '<div class="mr-reports">' + [[d.teamAName, d.teamAReported], [d.teamBName, d.teamBReported]].map(function (x) {
                return '<span class="mr-report' + (x[1] ? ' ok' : '') + '">' + esc(x[0]) + ': ' + (x[1] ? 'đã báo cáo' : 'chưa báo cáo') + '</span>';
            }).join('') + '</div>' : '';
        return '<section class="match-result card-etoms' + (done ? ' is-done' : d.openDisputeId ? ' is-dispute' : '') + '"><div class="body">' +
            '<div class="mr-icon" aria-hidden="true">' + icon + '</div><div class="mr-body"><div class="mr-label">Kết quả trận</div>' +
            '<h2>' + esc(title) + '</h2><p>' + esc(text) + '</p>' + reports +
            (actions ? '<div class="btn-row mt-2">' + actions + '</div>' : '') + '</div></div></section>';
    }

    // Một thẻ nội dung. style: null = cách thẻ dưới 18px (mặc định), '' = không thêm style.
    function card(title, body, style, bodyId) {
        var s = style == null ? 'margin-bottom:18px' : style;
        return '<div class="card-etoms"' + (s ? ' style="' + s + '"' : '') + '><div class="body"' + (bodyId ? ' id="' + bodyId + '"' : '') + '>' +
            (title ? '<h3>' + title + '</h3>' : '') + body + '</div></div>';
    }

    // MAT-02 / UC-21: cửa sổ điểm danh mở 30 phút trước giờ thi đấu, đóng đúng giờ thi đấu (BR-MATCH-01).
    function checkInWindowHtml(d) {
        var open = Ui.parseUtc(d.checkInOpenAt), kick = Ui.parseUtc(d.scheduledAt), now = new Date();
        if (!open || !kick) {
            // Trận chưa xếp giờ (giải tự hẹn giờ): đội trưởng điểm danh khi đội đã sẵn sàng.
            var free = d.myCaptainTeamId && !d.myTeamCheckedIn ? '<button class="btn btn-primary" data-act="self-checkin">Điểm danh đội tôi</button>' : '';
            return '<p class="hint mb-2">Trận chưa có giờ thi đấu. Khi đội đã sẵn sàng, đội trưởng bấm điểm danh; hai đội cùng điểm danh thì phòng chờ trận mở.</p>' +
                (free ? '<div class="btn-row mb-2">' + free + '</div>' : '');
        }
        var state = now < open ? 'Cửa sổ điểm danh mở lúc ' + hm(open) + ' (trước giờ thi đấu 30 phút).'
            : now < kick ? 'Cửa sổ điểm danh đang mở đến ' + hm(kick) + '.'
            : 'Cửa sổ điểm danh đã đóng lúc ' + hm(kick) + '.';
        var btn = '';
        if (d.myCaptainTeamId && !d.myTeamCheckedIn) {
            btn = now >= open && now < kick
                ? '<button class="btn btn-primary" data-act="self-checkin">Điểm danh đội tôi</button>'
                : '<button class="btn btn-ghost" disabled>Điểm danh đội tôi</button>';
        }
        return '<p class="hint mb-2">' + Ui.escapeHtml(state) + '</p>' + (btn ? '<div class="btn-row mb-2">' + btn + '</div>' : '');
    }

    // Khối Điểm danh: trạng thái từng đội đã ở bảng tỉ số; khối này chỉ cho đội trưởng / trọng tài khi trận còn chờ điểm danh.
    // (Máy chủ chỉ nhận điểm danh khi trận Chờ điểm danh / Sẵn sàng và đủ hai đội — trước 23/12 nút "Điểm danh hộ" còn hiện cả
    // lúc trận Đang diễn ra, bấm vào chỉ nhận câu lỗi.)
    function checkInCardHtml(d, v) {
        if (!v.checkInOpen || !(d.myCaptainTeamId || d.canManage)) return '';
        var manual = d.canManage && (!d.teamACheckedIn || !d.teamBCheckedIn)
            ? '<div class="btn-row">' +
              (d.teamACheckedIn ? '' : '<button class="btn btn-ghost" data-act="checkin" data-side="A">Điểm danh hộ ' + esc(d.teamAName) + '</button>') +
              (d.teamBCheckedIn ? '' : '<button class="btn btn-ghost" data-act="checkin" data-side="B">Điểm danh hộ ' + esc(d.teamBName) + '</button>') + '</div>'
            : '';
        return card('Điểm danh', checkInWindowHtml(d) + manual);
    }

    // Phòng đấu: đội trưởng xem và sao chép; chỉ trọng tài / Ban tổ chức nhập và sửa (góp ý 25/11).
    function roomCardHtml(d, v) {
        if (!(d.canManage || d.myCaptainTeamId) || !v.bothTeams || (v.closed && !d.roomCode)) return '';
        var html = '';
        if (d.roomCode) {
            html += '<div class="room-info">' +
                '<div class="room-field"><span class="room-label">Mã phòng</span><b class="room-value">' + esc(d.roomCode) + '</b>' +
                '<button type="button" class="btn btn-ghost btn-sm" data-copy="' + esc(d.roomCode) + '">Sao chép</button></div>' +
                (d.roomPassword ? '<div class="room-field"><span class="room-label">Mật khẩu</span><b class="room-value">' + esc(d.roomPassword) + '</b>' +
                    '<button type="button" class="btn btn-ghost btn-sm" data-copy="' + esc(d.roomPassword) + '">Sao chép</button></div>' : '') +
                '</div>';
        } else {
            html += '<p class="muted">' + (d.canSetRoom ? 'Chưa có thông tin phòng. Nhập mã phòng để hai đội vào đấu.' : 'Chưa có thông tin phòng. Trọng tài hoặc Ban tổ chức sẽ cập nhật mã phòng trước giờ thi đấu.') + '</p>';
        }
        if (d.canSetRoom) {
            html += '<form id="roomForm" class="btn-row" style="align-items:flex-start" novalidate>' +
                '<div><label>Mã phòng</label><input class="input" name="roomCode" maxlength="100" value="' + esc(d.roomCode || '') + '">' +
                '<span class="field-error" data-field-error="RoomCode"></span></div>' +
                '<div><label>Mật khẩu (tuỳ chọn)</label><input class="input" name="roomPassword" maxlength="100" value="' + esc(d.roomPassword || '') + '">' +
                '<span class="field-error" data-field-error="RoomPassword"></span></div>' +
                '<button class="btn btn-primary" type="submit" style="margin-top:26px">Lưu</button></form>';
        }
        return card('Phòng đấu', html);
    }

    // MAT-05: đội trưởng xin thay người — chọn theo tên thành viên đội mình (không bắt nhớ mã tài khoản).
    function substituteFormHtml(d, v) {
        if (!d.myCaptainTeamId || !v.playable) return '';
        var members = d.myTeamMembers || [];
        var slotLabel = function (s) { return s === 'STARTER' ? 'chính thức' : s === 'SUBSTITUTE' ? 'dự bị' : s; };
        var opts = function (preferSlot) {
            return '<option value="">— Chọn thành viên —</option>' + members.map(function (m) {
                return '<option value="' + m.accountId + '"' + (m.slot === preferSlot ? '' : ' class="text-muted"') + '>' +
                    esc(m.fullName) + ' (' + slotLabel(m.slot) + ')</option>';
            }).join('');
        };
        var hasSub = members.some(function (m) { return m.slot === 'SUBSTITUTE'; });
        return card('Xin thay người',
            '<p class="muted">Trọng tài hoặc Ban tổ chức sẽ duyệt yêu cầu trước khi người vào được thi đấu.</p>' +
            (hasSub ? '' : '<p class="field-hint">Đội chưa có thành viên dự bị; vẫn có thể đổi giữa các thành viên chính thức.</p>') +
            '<form id="subForm" class="btn-row" style="align-items:flex-end" novalidate>' +
            '<div><label>Người ra</label><select class="input" name="outAccountId" required>' + opts('STARTER') + '</select>' +
            '<span class="field-error" data-field-error="OutAccountId"></span></div>' +
            '<div><label>Người vào</label><select class="input" name="inAccountId" required>' + opts('SUBSTITUTE') + '</select>' +
            '<span class="field-error" data-field-error="InAccountId"></span></div>' +
            '<div style="flex:1 1 240px"><label>Lý do</label><input class="input" name="reason" minlength="5" maxlength="500" required placeholder="Ví dụ: tuyển thủ bị ốm">' +
            '<span class="field-error" data-field-error="Reason"></span></div>' +
            '<button class="btn btn-primary" type="submit">Gửi yêu cầu</button></form>');
    }

    // Công cụ trọng tài & Ban tổ chức (MAT-09..11). Trận đã xong thì chỉ còn nút cấp thẻ phạt; kết quả bị hủy sau
    // tranh chấp thì hiện lại để BTC xử tiếp (nhánh đang dừng ở trận này).
    function toolsCardHtml(d, v) {
        if (!d.canManage) return '';
        var decide = (v.closed && !d.awaitingDecision) || !v.bothTeams ? '' :
            '<button class="btn btn-ghost" data-act="walkover" data-winner="' + d.teamAId + '">Thắng trắng cho ' + esc(d.teamAName) + '</button>' +
            '<button class="btn btn-ghost" data-act="walkover" data-winner="' + d.teamBId + '">Thắng trắng cho ' + esc(d.teamBName) + '</button>' +
            '<button class="btn btn-ghost" data-act="rematch">Hủy &amp; đấu lại</button>' +
            '<button class="btn btn-ghost btn-danger-text" data-act="cancel-match">Hủy trận (xử thua cả hai đội)</button>' +
            '<button class="btn btn-ghost" data-act="disqualify" data-team="' + d.teamAId + '">Tước quyền ' + esc(d.teamAName) + '</button>' +
            '<button class="btn btn-ghost" data-act="disqualify" data-team="' + d.teamBId + '">Tước quyền ' + esc(d.teamBName) + '</button>';
        // UC-34: trọng tài / BTC cấp thẻ phạt cho đội của trận ở trang Kỷ luật của giải.
        return card('Công cụ trọng tài &amp; Ban tổ chức', '<div class="btn-row md-tools">' + decide +
            '<a class="btn btn-ghost" href="/tournament/discipline.html?id=' + d.tournamentId + '">Cấp thẻ phạt</a></div>', '');
    }

    function render(d) {
        detail = d;
        // v = các điều kiện dùng chung cho nhiều khối.
        var v = {
            bothTeams: !!(d.teamAId && d.teamBId),
            closed: ['VERIFIED', 'WALKOVER', 'CANCELLED'].indexOf(d.status) >= 0
        };
        // Chưa đủ hai đội (chờ đội thắng trận trước) thì chưa có gì để điểm danh / thay người / bỏ cuộc.
        v.checkInOpen = v.bothTeams && (d.status === 'PENDING' || d.status === 'READY');
        v.playable = v.bothTeams && ['PENDING', 'READY', 'LIVE'].indexOf(d.status) >= 0;
        document.title = d.teamAName + ' vs ' + d.teamBName + ' · ETOMS';

        root.innerHTML = '<div class="page-head">' + heroHtml(d) + '</div>' +
            resultCardHtml(d) +
            checkInCardHtml(d, v) +
            roomCardHtml(d, v) +
            substituteFormHtml(d, v) +
            (d.canManage ? card('Yêu cầu thay người', '<p class="muted">Đang tải...</p>', null, 'subList') : '') +
            // Phòng chờ (MAT-07 / UC-25) do match-lobby.js vẽ và tự làm mới.
            ((d.canManage || d.myCaptainTeamId) && v.bothTeams ? card('', '', null, 'lobby-box') : '') +
            toolsCardHtml(d, v) +
            (d.myCaptainTeamId && v.playable ? card('Đội tôi bỏ cuộc',
                '<button class="btn btn-ghost" data-act="forfeit" data-team="' + d.myCaptainTeamId + '">Xin bỏ cuộc trận này</button>', 'margin-top:18px') : '');

        // Bảng tỉ số + khối kết quả đặt trên khối Trực tiếp (UC-45/46, match-live.js); phần còn lại ở dưới.
        var headSlot = document.getElementById('match-head');
        var head = root.querySelector('.page-head');
        var result = root.querySelector('.match-result');
        if (headSlot && head) headSlot.replaceChildren.apply(headSlot, result ? [head, result] : [head]);
        if (d.canManage) loadSubRequests();
        var lobbyBox = document.getElementById('lobby-box');
        if (lobbyBox && window.MatchLobby) window.MatchLobby.mount(matchId, lobbyBox);
        redrawAtNextBoundary(d);
    }

    // Cửa sổ điểm danh mở / đóng theo GIỜ, không do ai lưu gì nên máy chủ không báo. Hẹn vẽ lại đúng lúc đó để nút
    // "Điểm danh đội tôi" tự bật / tắt và khối kết quả đổi câu, không cần F5 (23/12: trước đây nút cứ mờ tới khi tải lại).
    var boundaryTimer = null;
    function redrawAtNextBoundary(d) {
        clearTimeout(boundaryTimer);
        if (d.status !== 'PENDING' && d.status !== 'READY') return;
        var now = Date.now();
        var next = [d.checkInOpenAt, d.scheduledAt]
            .map(function (x) { var t = Ui.parseUtc(x); return t ? t.getTime() : NaN; })
            .filter(function (t) { return t > now; })
            .sort(function (a, b) { return a - b; })[0];
        if (!next || next - now > 6 * 3600 * 1000) return;   // xa quá thì thôi (trang hiếm khi mở lâu vậy)
        boundaryTimer = setTimeout(function () { keepInputs(load); }, next - now + 1000);
    }

    // Danh sách yêu cầu thay người cho trọng tài / BTC duyệt (MAT-06).
    var SUB_STATUS = { APPROVED: ['Đã duyệt', 'badge-active'], REJECTED: ['Từ chối', 'badge-danger'], CANCELLED: ['Đã hủy', 'badge-done'] };
    async function loadSubRequests() {
        var box = document.getElementById('subList');
        if (!box) return;
        try {
            // 19/12: máy chủ trả { message, data: [...] } — trước đây đọc thẳng như mảng nên luôn hiện "Chưa có yêu cầu nào".
            var res = await Api.get(api('/substitute-requests'));
            var list = Array.isArray(res) ? res : (res && Array.isArray(res.data) ? res.data : []);
            if (!list.length) { box.innerHTML = '<h3>Yêu cầu thay người</h3><p class="muted">Chưa có yêu cầu nào.</p>'; return; }
            box.innerHTML = '<h3>Yêu cầu thay người</h3>' + list.map(function (r) {
                var st = SUB_STATUS[r.status] || [r.status, 'badge-soft'];
                var actions = r.status === 'PENDING'
                    ? '<button class="btn btn-ghost" data-act="sub-approve" data-request="' + r.matchRequestId + '">Duyệt</button>' +
                      '<button class="btn btn-ghost" data-act="sub-reject" data-request="' + r.matchRequestId + '">Từ chối</button>'
                    : '<span class="badge ' + st[1] + '">' + esc(st[0]) + '</span>';
                return '<p>' + esc(r.outName) + ' → ' + esc(r.inName) + ' (' + esc(r.reason) + ') ' + actions + '</p>';
            }).join('');
        } catch (e) { box.innerHTML = '<h3>Yêu cầu thay người</h3><p class="muted">Không tải được.</p>'; }
    }

    // ===== 3. Thao tác =====

    // Gửi một thao tác: khóa nút trong lúc chờ (khỏi bấm hai lần), xong thì báo và vẽ lại; lỗi thì báo và mở lại nút.
    async function send(btn, request) {
        if (btn) btn.disabled = true;
        try {
            var res = await request();
            Ui.showAlert(flash, 'success', res.message);
            await load();
            return true;
        } catch (err) {
            Ui.showAlert(flash, 'danger', err.message);
            if (btn && document.contains(btn)) btn.disabled = false;
            return false;
        }
    }

    // Hỏi lý do (bắt buộc 5–500 ký tự, ghi vào nhật ký trận). Bấm Hủy thì trả null.
    function askReason(label) {
        return window.etomsPrompt(label, {
            title: 'Nhập lý do', placeholder: 'Lý do sẽ được ghi vào nhật ký trận đấu',
            required: true, minLength: 5, maxLength: 500
        });
    }

    // Thao tác cần hỏi lại rồi nhập lý do: confirmText = null thì bỏ bước hỏi lại.
    async function confirmThenSend(btn, confirmText, reasonLabel, path, body) {
        if (confirmText && !(await etomsConfirm(confirmText))) return;
        var reason = await askReason(reasonLabel);
        if (reason === null) return;
        body.reason = reason;
        await send(btn, function () { return Api.post(api(path), body); });
    }

    // UC-26 bước 3 / A2: cho Ban tổ chức thấy trước các trận đã đánh phía sau cũng sẽ bị hủy kết quả.
    async function rematchConfirmText() {
        var impact = [];
        try { impact = (await Api.get(api('/rematch-preview'))).data || []; } catch (e) { impact = []; }
        var msg = 'Hủy kết quả hiện tại và đấu lại từ đầu?';
        if (impact.length) msg += ' Các trận đã đánh phía sau cũng sẽ bị hủy kết quả và đấu lại: ' +
            impact.map(function (x) { return '#' + x.matchId + ' ' + x.label + ' (' + x.status + ')'; }).join('; ') + '.';
        return msg;
    }

    // Mỗi nút data-act="…" một hàm. Các nút được vẽ lại sau mỗi lần tải nên chỉ gắn MỘT bộ nghe trên #match-root.
    var ACTIONS = {
        'self-checkin': function (btn) {
            return send(btn, function () { return Api.post(api('/self-checkin'), {}); });
        },
        'checkin': function (btn) {
            return confirmThenSend(btn, null, 'Lý do điểm danh thủ công:', '/checkin', { teamSide: btn.dataset.side });
        },
        'walkover': function (btn) {
            return confirmThenSend(btn, 'Xác nhận xử thắng trắng cho đội này?', 'Lý do xử thắng trắng:', '/walkover',
                { winnerTeamId: parseInt(btn.dataset.winner, 10) });
        },
        'rematch': async function (btn) {
            return confirmThenSend(btn, await rematchConfirmText(), 'Lý do đấu lại:', '/rematch', {});
        },
        'cancel-match': function (btn) {
            return confirmThenSend(btn, 'Hủy trận và xử thua cả hai đội? Không đội nào đi tiếp từ trận này: ở vòng loại trực tiếp, đối thủ ở trận sau được xử thắng trắng; ở vòng bảng, mỗi đội tính một trận thua. Thao tác này không hoàn tác được (muốn đánh lại thì dùng "Hủy & đấu lại").',
                'Lý do hủy trận:', '/cancel', {});
        },
        'disqualify': function (btn) {
            return confirmThenSend(btn, 'Xác nhận tước quyền thi đấu của đội này? Đội rời giải và mọi trận còn lại của đội được xử thắng trắng cho đối thủ.',
                'Lý do tước quyền thi đấu:', '/disqualify', { teamId: parseInt(btn.dataset.team, 10) });
        },
        'forfeit': function (btn) {
            return confirmThenSend(btn, 'Xác nhận đội bạn xin bỏ cuộc trận này?', 'Lý do bỏ cuộc:', '/forfeit',
                { teamId: parseInt(btn.dataset.team, 10) });
        },
        'sub-approve': function (btn) { return decideSub(btn, true); },
        'sub-reject': function (btn) { return decideSub(btn, false); }
    };

    // Duyệt / từ chối thay người: vẽ lại cả trang (load) cũng tải lại danh sách yêu cầu.
    function decideSub(btn, approve) {
        return send(btn, function () { return Api.post(api('/substitute-requests/' + btn.dataset.request + '/decide'), { approve: approve }); });
    }

    async function copyText(btn) {
        var text = btn.getAttribute('data-copy');
        try { await navigator.clipboard.writeText(text); }
        catch (e) { var ta = document.createElement('textarea'); ta.value = text; document.body.appendChild(ta); ta.select(); try { document.execCommand('copy'); } catch (x) { } ta.remove(); }
        var old = btn.textContent; btn.textContent = 'Đã sao chép'; setTimeout(function () { btn.textContent = old; }, 1500);
    }

    function onRootClick(e) {
        var copy = e.target.closest('[data-copy]');
        if (copy && root.contains(copy)) { copyText(copy); return; }
        var btn = e.target.closest('[data-act]');
        if (!btn || !root.contains(btn) || btn.disabled || !ACTIONS[btn.dataset.act]) return;
        ACTIONS[btn.dataset.act](btn);
    }

    async function saveRoom(form) {
        Ui.clearFieldErrors(form);
        var fd = new FormData(form);
        var code = String(fd.get('roomCode') || '').trim(), pw = String(fd.get('roomPassword') || '').trim();
        var errs = {};
        if (!code) errs.RoomCode = 'Vui lòng nhập mã phòng.';
        else if (code.length > 100) errs.RoomCode = 'Mã phòng tối đa 100 ký tự.';
        if (pw.length > 100) errs.RoomPassword = 'Mật khẩu phòng tối đa 100 ký tự.';
        if (Object.keys(errs).length) { Ui.applyFieldErrors(form, errs); return; }
        var btn = form.querySelector('[type="submit"]');
        btn.disabled = true;
        try {
            var res = await Api.put(api('/room'), { roomCode: code, roomPassword: pw || null });
            Ui.showAlert(flash, 'success', res.message);
            load();
        } catch (err) {
            btn.disabled = false;
            Ui.applyFieldErrors(form, err.fieldErrors);
            Ui.showAlert(flash, 'danger', err.message);
        }
    }

    function sendSubstitute(form) {
        var fd = new FormData(form);
        if (!fd.get('outAccountId') || !fd.get('inAccountId') || !String(fd.get('reason') || '').trim()) {
            Ui.showAlert(flash, 'danger', 'Chọn người ra, người vào và ghi lý do thay người.');
            return;
        }
        return send(form.querySelector('[type="submit"]'), function () {
            return Api.post(api('/substitute-requests'), {
                teamId: detail.myCaptainTeamId,
                outAccountId: parseInt(fd.get('outAccountId'), 10),
                inAccountId: parseInt(fd.get('inAccountId'), 10),
                reason: fd.get('reason')
            });
        });
    }

    function onRootSubmit(e) {
        if (e.target.id === 'roomForm') { e.preventDefault(); saveRoom(e.target); }
        else if (e.target.id === 'subForm') { e.preventDefault(); sendSubstitute(e.target); }
    }

    // ===== 4. Khởi động =====

    // Chỉ có tin nhắn phòng chờ mới thì không vẽ lại cả trang (phòng chờ tự lấy tin, giữ chỗ đang gõ). Tin nhắn mới phát
    // "matchchatmessage:*" kèm chủ đề của trận / đội / giải có mã; thiếu chủ đề theo LOẠI khác (match:*, matchreport:*…)
    // nghĩa là chỉ có tin nhắn đổi.
    function onlyLobbyChat(got) {
        return got.every(function (t) { return t.indexOf('matchchatmessage:') === 0 || /^(match|team|account|tournament):\d+$/.test(t); });
    }

    document.addEventListener('etoms:layout-ready', async function () {
        matchId = Ui.qsInt('id');
        root = document.getElementById('match-root');
        flash = document.getElementById('flash');
        if (!matchId) { root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Thiếu mã trận đấu</h3></div></div>'; return; }
        root.addEventListener('click', onRootClick);
        root.addEventListener('submit', onRootSubmit);
        // Khách cũng xem được trang trận (LIVE-02); API chỉ trả mã phòng và nút thao tác cho trọng tài / BTC / đội trưởng.
        // Lấy phiên đăng nhập (nếu có) trước để API biết ai đang xem.
        await Ui.currentUser();
        load();
        // Thời gian thực (04/12): trọng tài điểm danh / nhập tỉ số, đội kia báo cáo… thì trang trận tự vẽ lại.
        // 14/12: trước đây trang HOÃN vẽ lại khi con trỏ đang ở một ô nhập (chat phòng chờ, mã phòng, tỉ số…) — trang của
        // Ban tổ chức gần như luôn có ô đang chọn nên đội trưởng điểm danh mà BTC không thấy, phải F5. Nay vẽ lại ngay
        // (whileTyping) nhưng giữ nguyên chữ đang gõ dở, ô đang chọn và vị trí con trỏ.
        if (window.EtomsLive) EtomsLive.watch(null, function (got) {
            if (onlyLobbyChat(got)) return;
            return keepInputs(load);
        }, { whileTyping: true });
    });
})();
