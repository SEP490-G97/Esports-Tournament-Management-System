// Trang Đăng ký giải (luồng chính 3): đội trưởng chọn đội + đội hình, đọc thể lệ, (giải có lệ phí) tải biên lai,
// rồi gửi đơn hoặc lưu nháp. Hết suất thì đơn vào danh sách chờ. Thứ tự trong file:
//   1. Trạng thái trang   2. Vẽ từng khối (tóm tắt, đội, đội hình, thể lệ, lệ phí)   3. Gửi đơn   4. Khởi động
(function () {
    // ===== 1. Trạng thái trang =====
    var query = new URLSearchParams(location.search);
    var tournamentId = Number(query.get('tournamentId'));
    var draftRegistrationId = Number(query.get('draftRegistrationId')) || null;
    var options = null;      // /registration-options: giải, đội của tôi, luật đội hình
    var submitted = false;   // đã gửi / lưu xong thì không vẽ lại form nữa

    // Mã cộng tác viên (?ref=) nhớ theo giải để còn dùng khi đội trưởng quay lại sau.
    var promotionLinkCode = query.get('ref') || localStorage.getItem('etoms-affiliate-code:' + tournamentId);
    if (promotionLinkCode) {
        promotionLinkCode = promotionLinkCode.trim().toUpperCase();
        localStorage.setItem('etoms-affiliate-code:' + tournamentId, promotionLinkCode);
    }

    var el = function (id) { return document.getElementById(id); };
    var flash = el('registration-flash');

    function isTeamEligible(team) { return team.members.length >= options.starterCount; }

    // ===== 2. Vẽ từng khối =====

    // Tiêu đề + số suất còn lại. Hết suất thì báo đơn sẽ vào danh sách chờ (gọi lại mỗi khi có đội khác đăng ký).
    function renderSummary() {
        el('tournament-name').textContent = 'Đăng ký: ' + options.tournamentName;
        el('tournament-summary').textContent =
            options.gameName + ' · Nhận đăng ký đến ' + (options.regCloseAt ? Ui.fmtDateTime(options.regCloseAt) : '—') +
            ' · Còn ' + options.availableSlots + '/' + options.maxTeams + ' suất' +
            (options.minTeams ? ' · Cần ít nhất ' + options.minTeams + ' đội được duyệt để khai mạc.' : '.');

        var full = options.availableSlots <= 0;
        var note = el('waitlist-note');
        note.hidden = !full;
        note.innerHTML = full
            ? '<b>Giải đã đủ ' + Number(options.maxTeams) + ' suất.</b> Đơn của đội sẽ vào <b>danh sách chờ</b> theo thứ tự gửi. ' +
              'Khi có đội rút đơn hoặc bị từ chối, đội đầu danh sách được mời vào và có 24 giờ để xác nhận nhận suất ' +
              '(xem vị trí chờ ở <a href="/registration/mine.html">Đơn của đội tôi</a>).'
            : '';
        el('submit-registration').textContent = full ? 'Gửi đơn vào danh sách chờ' : 'Gửi đơn đăng ký';
    }

    // Luật đội hình của giải, nói đúng từng yêu cầu (trước 23/12 câu này ghép nhầm cờ IGN với cờ giấy tờ).
    function rosterRulesText() {
        var needs = [];
        if (options.requireInGameName) needs.push('tên trong game (IGN)');
        if (options.requireIdentityDocument) needs.push('giấy tờ định danh');
        return 'Chọn đúng ' + options.starterCount + ' tuyển thủ chính thức và tối đa ' + options.maxSubstitutes + ' dự bị.' +
            (needs.length ? ' Mọi người trong đội hình phải có ' + needs.join(' và ') + '.' : '');
    }

    // Ô chọn đội: đội chưa đủ người vẫn hiện (để biết lý do) nhưng không chọn được; kèm lối tắt đi mời thêm người.
    function renderTeamSelect() {
        var select = el('team-select');
        var eligible = options.teams.filter(isTeamEligible);
        select.innerHTML = options.teams.length
            ? options.teams.map(function (team) {
                var ok = isTeamEligible(team);
                return '<option value="' + team.teamId + '"' + (ok ? '' : ' disabled') + '>' +
                    Ui.escapeHtml(team.teamName) + ' [' + Ui.escapeHtml(team.teamTag) + ']' +
                    (ok ? '' : ' — chưa đủ người (' + team.members.length + '/' + options.starterCount + ')') + '</option>';
            }).join('')
            : '<option value="">Không có đội đủ điều kiện</option>';
        if (eligible.length) select.value = String(eligible[0].teamId);
        el('roster-rules').textContent = rosterRulesText();
        document.querySelectorAll('#registration-form [type="submit"]').forEach(function (button) {
            button.disabled = eligible.length === 0;
        });

        var short = options.teams.filter(function (t) { return !isTeamEligible(t); });
        el('team-eligibility').innerHTML = short.length
            ? '<div class="alert alert-warning mt-2 mb-0" style="font-size:.9rem">Giải yêu cầu đúng <strong>' + options.starterCount +
              '</strong> tuyển thủ chính thức. ' + short.map(function (t) {
                  return '<strong>' + Ui.escapeHtml(t.teamName) + '</strong> mới có ' + t.members.length + ' thành viên — ' +
                      '<a href="/team/invites.html?id=' + t.teamId + '">tạo mã mời thêm thành viên</a>';
              }).join('; ') + '.</div>'
            : '';
    }

    // Đội hình của đội đang chọn: mỗi người một dòng lưới (tên | vị trí trong giải | tình trạng) để mọi dòng thẳng hàng.
    function renderRoster() {
        var selectedTeamId = Number(el('team-select').value);
        var team = options.teams.find(function (item) { return item.teamId === selectedTeamId && isTeamEligible(item); });
        var root = el('roster-list');
        el('lineup-error').textContent = '';
        if (!team) {
            root.innerHTML = '<div class="item-sub">Không có đội chưa đăng ký phù hợp với tựa game này.</div>';
            return;
        }
        root.innerHTML = '<div class="lineup-grid" role="list">' +
            '<div class="lineup-row lineup-head" aria-hidden="true"><span>Thành viên</span><span>Vị trí trong giải</span><span>Tình trạng</span></div>' +
            team.members.map(rosterRowHtml).join('') + '</div>';
    }

    function rosterRowHtml(member) {
        var defaultSlot = member.teamSlot === 'STARTER' ? 'STARTER' : 'SUBSTITUTE';
        var missingIgn = options.requireInGameName && !member.inGameName;
        var missingDocument = options.requireIdentityDocument && !member.hasIdentityDocument;
        var badges = (missingIgn ? '<span class="badge badge-gold">Thiếu IGN</span>' : '') +
            (missingDocument ? '<span class="badge badge-gold">Thiếu giấy tờ</span>' : '');
        var option = function (value, label) {
            return '<option value="' + value + '"' + (defaultSlot === value ? ' selected' : '') + '>' + label + '</option>';
        };
        return '<div class="lineup-row" role="listitem">' +
            '<div class="lineup-who"><span class="lineup-av" aria-hidden="true">' + Ui.avatarInner(member.avatarUrl, member.fullName) + '</span>' +
            '<div><div class="item-title">' + Ui.escapeHtml(member.fullName) + '</div>' +
            '<div class="item-sub">' + (member.inGameName ? 'IGN: ' + Ui.escapeHtml(member.inGameName) : 'Chưa khai báo IGN') + '</div></div></div>' +
            '<label class="visually-hidden" for="lineup-' + member.accountId + '">Vị trí của ' + Ui.escapeHtml(member.fullName) + '</label>' +
            '<select class="select lineup-slot" id="lineup-' + member.accountId + '" data-account-id="' + member.accountId + '">' +
            '<option value="">Không chọn</option>' + option('STARTER', 'Chính thức') + option('SUBSTITUTE', 'Dự bị') +
            '</select>' +
            '<div class="lineup-status">' + (badges || '<span class="badge badge-active">Đủ điều kiện</span>') + '</div>' +
            '</div>';
    }

    // Thể lệ: máy chủ đã lọc thành HTML an toàn (RichTextSanitizer.ToDisplayHtml) nên gán innerHTML để giữ định dạng.
    function renderRulebook() {
        el('rulebook-version').textContent = options.rulebookVersion;
        var box = el('rulebook-content');
        if (options.rulebookContent) box.innerHTML = options.rulebookContent;
        else box.textContent = 'Giải chưa công bố nội dung thể lệ.';
    }

    // Lệ phí (chỉ giải có phí): nơi nhận, số tiền, và biên lai có bắt buộc không. ETOMS chỉ lưu minh chứng (LI-02).
    function renderPayment() {
        var section = el('payment-section');
        section.hidden = options.entryFee <= 0;
        if (section.hidden) return;
        el('payment-proof-hint').textContent = (options.requirePaymentProof
            ? 'Giải yêu cầu biên lai trước khi gửi đơn.' : 'Tải biên lai nếu có.') +
            ' ETOMS chỉ lưu bằng chứng, không thực hiện hoặc xác minh giao dịch.';
        el('payment-bank-info').textContent = options.bankAccountInfo || 'Ban tổ chức chưa cung cấp thông tin tài khoản nhận lệ phí.';
        el('payment-amount').textContent = Number(options.entryFee).toLocaleString('vi-VN') + ' đ';
        el('payment-proof').required = options.requirePaymentProof;
        el('payment-proof-required').hidden = !options.requirePaymentProof;
    }

    // Mở lại bản nháp (?draftRegistrationId=): chọn lại đội và vị trí từng người như lúc lưu. Người KHÔNG có trong
    // bản nháp phải về "Không chọn" (trước 23/12 họ giữ vị trí mặc định nên gửi tiếp là lọt thêm người vào đơn).
    async function applyDraft() {
        var draft = (await Api.get('/api/registrations/' + draftRegistrationId)).data;
        if (draft.tournamentId !== tournamentId || draft.status !== 'DRAFT') {
            throw new Error('Bản nháp không thuộc giải này hoặc không còn chỉnh sửa được.');
        }
        el('team-select').value = draft.teamId;
        renderRoster();
        var slotOf = {};
        (draft.lineup || []).forEach(function (member) { slotOf[member.accountId] = member.slot; });
        document.querySelectorAll('.lineup-slot').forEach(function (select) {
            select.value = slotOf[select.dataset.accountId] || '';
        });
    }

    async function fetchOptions() {
        if (!Number.isInteger(tournamentId) || tournamentId <= 0) throw new Error('Liên kết đăng ký thiếu mã giải hợp lệ.');
        options = (await Api.get('/api/tournaments/' + tournamentId + '/registration-options')).data;
    }

    async function loadPage() {
        await fetchOptions();
        renderSummary();
        renderTeamSelect();
        renderRulebook();
        renderPayment();
        renderRoster();
        if (draftRegistrationId) await applyDraft();
    }

    // ===== 3. Gửi đơn / lưu nháp =====

    function collectLineup() {
        return Array.from(document.querySelectorAll('.lineup-slot'))
            .filter(function (select) { return !!select.value; })
            .map(function (select) { return { accountId: Number(select.dataset.accountId), slot: select.value }; });
    }

    // Kiểm trước ở trình duyệt (cùng luật với máy chủ). Trả về false nếu đã báo lỗi.
    function checkBeforeSend(lineup, isDraft, file) {
        if (!isDraft) {
            var starters = lineup.filter(function (member) { return member.slot === 'STARTER'; }).length;
            if (starters !== options.starterCount) {
                el('lineup-error').textContent = 'Chọn chính xác ' + options.starterCount + ' tuyển thủ chính thức.';
                return false;
            }
            if (!el('accept-rulebook').checked) {
                Ui.showAlert(flash, 'danger', 'Bạn cần đồng ý với thể lệ giải trước khi gửi.');
                el('accept-rulebook').focus();
                return false;
            }
            // Giải miễn phí không có khung biên lai — chỉ đòi khi có lệ phí, giống máy chủ (lỗi 22/11).
            if (options.requirePaymentProof && options.entryFee > 0 && !file) {
                Ui.showAlert(flash, 'danger', 'Giải yêu cầu tải biên lai lệ phí.');
                el('payment-proof').focus();
                return false;
            }
        }
        if (file) {
            var extension = file.name.slice(file.name.lastIndexOf('.')).toLowerCase();
            if (['.jpg', '.jpeg', '.png', '.pdf'].indexOf(extension) < 0 || file.size === 0 || file.size > 10 * 1024 * 1024) {
                Ui.showAlert(flash, 'danger', 'Biên lai phải là JPG, PNG hoặc PDF và không vượt quá 10 MB.');
                return false;
            }
        }
        return true;
    }

    // Gửi / lưu xong: thay form bằng lời xác nhận (+ nút sửa tiếp nếu là bản nháp).
    function showDone(isDraft, message) {
        submitted = true;
        Ui.showAlert(flash, 'success', message);
        el('registration-panel').innerHTML =
            '<div class="empty"><h2>' + (isDraft ? 'Đã lưu bản nháp' : 'Đã tiếp nhận đơn') + '</h2><p>' + Ui.escapeHtml(message) + '</p>' +
            (isDraft ? '<a class="btn btn-primary" href="/registration/register.html?tournamentId=' + tournamentId +
                '&draftRegistrationId=' + draftRegistrationId + '">Tiếp tục chỉnh sửa</a> ' : '') +
            '<a class="btn btn-ghost" href="/registration/mine.html">Xem đơn đăng ký</a></div>';
    }

    async function onSubmit(event) {
        event.preventDefault();
        var form = event.currentTarget;
        Ui.clearFieldErrors(form);
        Ui.clearAlert(flash);
        el('lineup-error').textContent = '';

        var isDraft = !!(event.submitter && event.submitter.name === 'saveAsDraft');
        var lineup = collectLineup();
        var file = el('payment-proof').files[0];
        if (!checkBeforeSend(lineup, isDraft, file)) return;

        var body = new FormData();
        body.append('teamId', el('team-select').value);
        body.append('lineupJson', JSON.stringify(lineup));
        body.append('saveAsDraft', isDraft ? 'true' : 'false');
        body.append('acceptRulebook', 'true');
        if (promotionLinkCode) body.append('promotionLinkCode', promotionLinkCode);
        if (file && !isDraft) body.append('paymentProof', file);

        var buttons = form.querySelectorAll('[type="submit"]');
        buttons.forEach(function (b) { b.disabled = true; });
        try {
            var response = await Api.postForm('/api/tournaments/' + tournamentId + '/registrations', body);
            if (isDraft) draftRegistrationId = response.data.registrationId;
            showDone(isDraft, response.message || (isDraft ? 'Đã lưu bản nháp.' : 'Đã gửi đơn đăng ký.'));
        } catch (error) {
            Ui.applyFieldErrors(form, error.fieldErrors);
            Ui.showAlert(flash, 'danger', error.message || 'Không thể gửi đơn đăng ký.');
            buttons.forEach(function (b) { b.disabled = false; });
        }
    }

    // ===== 4. Khởi động =====
    document.addEventListener('DOMContentLoaded', async function () {
        var me = await Ui.requireAuth(['PLAYER']);
        if (!me) return;

        try {
            await loadPage();
        } catch (error) {
            el('registration-panel').hidden = true;
            Ui.showAlert(flash, 'danger', error.message || 'Không thể tải thông tin đăng ký.');
            return;
        }
        el('team-select').addEventListener('change', renderRoster);
        el('registration-form').addEventListener('submit', onSubmit);

        // Thời gian thực: đội khác đăng ký / rút đơn thì chỉ cập nhật số suất và ghi chú danh sách chờ — KHÔNG vẽ lại
        // đội hình đang chọn dở, và sau khi đã gửi thì giữ nguyên lời xác nhận (trước 23/12 cả trang tự tải lại).
        if (window.EtomsLive) EtomsLive.watch(null, async function () {
            if (submitted) return;
            try { await fetchOptions(); renderSummary(); } catch (e) { /* giữ số cũ */ }
        }, { whileTyping: true });
    });
})();
