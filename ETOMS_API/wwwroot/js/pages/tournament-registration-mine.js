// Trang "Đơn của đội tôi" (luồng chính 3): mọi đơn đăng ký giải của các đội tôi làm đội trưởng — trạng thái, vị trí
// danh sách chờ, đội hình, lệ phí — cùng các thao tác: nhận suất (danh sách chờ), tải biên lai, sửa nháp, rút đơn.
// Thứ tự trong file: 1. Nhãn & lời cảnh báo   2. Vẽ từng thẻ đơn   3. Lọc + phân trang   4. Thao tác   5. Khởi động
(function () {
    var root = document.getElementById('my-registrations');
    var flash = document.getElementById('registration-flash');
    var registrations = [];
    // Đội trưởng lâu năm có thể có hàng trăm đơn: chỉ vẽ PAGE đơn đầu, bấm "Xem thêm" để mở tiếp.
    var PAGE = 10;
    var shown = PAGE;

    // ===== 1. Nhãn & lời cảnh báo =====

    var STATUS_LABEL = {
        DRAFT: 'Bản nháp', PENDING: 'Chờ xét duyệt', APPROVED: 'Đã duyệt', REJECTED: 'Bị từ chối',
        WAITLISTED: 'Danh sách chờ', WITHDRAWN: 'Đã rút', DISQUALIFIED: 'Bị loại', EXPIRED: 'Hết hạn'
    };
    // Màu nhãn: chờ = vàng, đã duyệt = xanh lá, từ chối / bị loại / hết hạn = đỏ, danh sách chờ = xanh dương, đã rút / nháp = xám
    var STATUS_CLASS = {
        PENDING: 'badge-gold', APPROVED: 'badge-active', REJECTED: 'badge-danger', DISQUALIFIED: 'badge-danger', EXPIRED: 'badge-danger',
        WAITLISTED: 'badge-soft', WITHDRAWN: 'badge-done', DRAFT: 'badge-done'
    };
    var PAYMENT_LABEL = { UNPAID: 'Chưa nộp', PROOF_SUBMITTED: 'Chờ đối soát', CONFIRMED: 'Đã xác nhận', REFUNDED: 'Đã hoàn' };

    function canWithdraw(status) { return ['DRAFT', 'PENDING', 'APPROVED', 'WAITLISTED'].indexOf(status) >= 0; }
    function money(value) { return Number(value).toLocaleString('vi-VN') + ' đ'; }

    // Cảnh báo trước khi rút đơn (28/11, giống trang giải — bracket-view.js): lệ phí đã nộp không được hoàn; suất trống
    // mời ngay đội đầu danh sách chờ, đội đó được báo và phải nộp lệ phí mới vào giải.
    function withdrawWarning(r) {
        var fee = Number(r.entryFee) || 0;
        var paid = fee > 0 && (r.paymentStatus === 'PROOF_SUBMITTED' || r.paymentStatus === 'CONFIRMED');
        var team = r.teamName || 'của bạn';
        if (r.status === 'DRAFT') return 'Hủy đơn nháp của đội ' + team + '? Đơn đã hủy không khôi phục được.';
        var head = r.status === 'WAITLISTED'
            ? 'Đội ' + team + ' sẽ rời danh sách chờ của giải.'
            : 'Đội ' + team + ' sẽ rời giải. Suất của đội được mời ngay cho đội đứng đầu danh sách chờ (nếu có) — đội đó nhận thông báo, có 24 giờ để xác nhận' +
              (fee > 0 ? ' và phải nộp lệ phí ' + money(fee) + ' mới được vào giải' : '') + '.';
        return head + (paid ? ' Lệ phí ' + money(fee) + ' đội đã nộp sẽ KHÔNG được hoàn lại.' : '') + ' Đơn đã rút không khôi phục được. Vẫn rút đơn?';
    }

    // ===== 2. Vẽ từng thẻ đơn =====

    function lineupHtml(item) {
        return (item.lineup || []).map(function (member) {
            return '<div class="item-sub">' + (member.slot === 'STARTER' ? 'Chính thức' : 'Dự bị') +
                ' · ' + Ui.escapeHtml(member.fullName) + (member.inGameName ? ' · IGN: ' + Ui.escapeHtml(member.inGameName) : '') +
                (member.positionName ? ' · Vị trí: ' + Ui.escapeHtml(member.positionName) : '') + '</div>';
        }).join('');
    }

    function paymentHtml(item) {
        var records = (item.paymentRecords || []).map(function (record) {
            return '<div class="item-sub">' + (record.recordKind === 'REFUND' ? 'Hoàn tiền' : 'Biên lai') +
                (record.declaredAmount !== null ? ' · ' + money(record.declaredAmount) : '') +
                (record.downloadUrl ? ' · <a href="' + Ui.escapeHtml(record.downloadUrl) + '" data-private-file="' + Ui.escapeHtml(record.fileName || 'bien-lai') + '">Xem tệp</a>' : '') +
                (record.note ? ' · ' + Ui.escapeHtml(record.note) : '') + '</div>';
        }).join('');
        return '<div class="mt-3"><strong>Lệ phí: ' +
            (item.entryFee > 0 ? money(item.entryFee) + ' · ' + Ui.escapeHtml(PAYMENT_LABEL[item.paymentStatus] || item.paymentStatus) : 'Miễn phí') +
            '</strong>' + records + '</div>';
    }

    // Đội đầu danh sách chờ được mời nhận suất: có hạn xác nhận (24 giờ) và nút nhận.
    function offerHtml(item) {
        if (!item.waitlistExpiresAt) return '';
        return '<div class="field-hint">Được mời nhận suất; xác nhận trước ' + Ui.escapeHtml(Ui.fmtDateTime(item.waitlistExpiresAt)) + '.</div>' +
            '<button type="button" class="btn btn-primary" data-accept-offer="' + item.registrationId + '">Xác nhận nhận suất</button>';
    }

    // Giải có lệ phí + bắt buộc biên lai mà đội chưa nộp: khung tải biên lai ngay trên thẻ.
    function proofFormHtml(item) {
        if (!(item.paymentStatus === 'UNPAID' && item.requirePaymentProof && item.entryFee > 0)) return '';
        return '<form class="payment-proof-form" data-registration-id="' + item.registrationId + '">' +
            '<label>Biên lai lệ phí <input class="input" name="file" type="file" accept=".jpg,.jpeg,.png,.pdf" required /></label>' +
            '<button class="btn btn-ghost" type="submit">Tải biên lai</button></form>';
    }

    function buttonsHtml(item) {
        var editDraft = item.status === 'DRAFT'
            ? '<a class="btn btn-primary" href="/registration/register.html?tournamentId=' + item.tournamentId +
              '&draftRegistrationId=' + item.registrationId + '">Tiếp tục chỉnh sửa nháp</a>'
            : '';
        // GRL: giải có bộ luật theo tựa game thì đội trưởng xếp vị trí cho từng người chính thức (trang tự báo nếu giải chưa chọn bộ luật / đã khóa).
        var positions = ['PENDING', 'APPROVED', 'WAITLISTED'].indexOf(item.status) >= 0
            ? '<a class="btn btn-ghost" href="/registration/lineup-positions.html?id=' + Number(item.registrationId) + '">Xếp vị trí đội hình</a>'
            : '';
        var withdraw = canWithdraw(item.status)
            ? '<button type="button" class="btn btn-ghost" data-withdraw="' + item.registrationId + '">Rút đơn</button>'
            : '';
        return '<div class="btn-row mt-3">' + editDraft + positions + withdraw + '</div>';
    }

    function cardHtml(item) {
        return '<article class="feature-card registration-mine-card">' +
            '<div class="d-flex justify-content-between gap-3 flex-wrap"><div><h2>' + Ui.escapeHtml(item.tournamentName) + '</h2>' +
            '<div class="muted-copy">' + Ui.escapeHtml(item.teamName) + ' [' + Ui.escapeHtml(item.teamTag) + ']</div></div>' +
            '<span class="badge ' + (STATUS_CLASS[item.status] || 'badge-soft') + '">' + Ui.escapeHtml(STATUS_LABEL[item.status] || item.status) + '</span></div>' +
            (item.status === 'WAITLISTED' ? '<p class="field-hint mt-2">Vị trí chờ: ' + Number(item.waitlistPosition) + ' · ' + Number(item.waitlistAheadCount) + ' đội phía trước.</p>' : '') +
            (item.reviewNote ? '<p class="field-hint mt-2">' + Ui.escapeHtml(item.reviewNote) + '</p>' : '') +
            (item.rulebookVersionAccepted ? '<p class="item-sub mt-2">Đã đồng ý thể lệ phiên bản ' + Number(item.rulebookVersionAccepted) +
                ' lúc ' + Ui.escapeHtml(Ui.fmtDateTime(item.consentAt)) + '.</p>' : '') +
            '<div class="mt-3"><strong>Đội hình</strong>' + lineupHtml(item) + '</div>' +
            paymentHtml(item) + offerHtml(item) + proofFormHtml(item) + buttonsHtml(item) +
            '</article>';
    }

    function emptyHtml(filtered) {
        return '<div class="card-etoms"><div class="empty"><h3>' +
            (filtered ? 'Không tìm thấy đơn phù hợp' : 'Chưa có đơn đăng ký') + '</h3><p>' +
            (filtered ? 'Thử thay đổi trạng thái hoặc từ khóa tìm kiếm.' : 'Khi đội của bạn gửi đơn tham gia giải, trạng thái sẽ hiển thị tại đây.') +
            '</p>' + (filtered ? '<button type="button" class="btn btn-ghost" id="clear-registration-filters">Xóa bộ lọc</button>' : '') +
            '</div></div>';
    }

    // ===== 3. Lọc + phân trang =====

    function filterValues() {
        return {
            status: document.getElementById('registration-status-filter').value,
            term: document.getElementById('registration-search').value.trim().toLocaleLowerCase('vi')
        };
    }

    function render() {
        var f = filterValues();
        var items = registrations.filter(function (item) {
            var searchable = ((item.tournamentName || '') + ' ' + (item.teamName || '') + ' ' + (item.teamTag || '')).toLocaleLowerCase('vi');
            return (f.status === 'ALL' || item.status === f.status) && (!f.term || searchable.indexOf(f.term) >= 0);
        });
        var actionable = registrations.filter(function (item) { return ['DRAFT', 'PENDING', 'WAITLISTED'].indexOf(item.status) >= 0; }).length;
        document.getElementById('registration-summary').innerHTML =
            '<strong>' + registrations.length + '</strong> đơn tất cả' +
            '<span class="registration-summary-separator" aria-hidden="true">·</span>' +
            '<strong>' + actionable + '</strong> cần theo dõi';

        if (!items.length) { root.innerHTML = emptyHtml(f.status !== 'ALL' || !!f.term); return; }
        var rest = items.length - shown;
        root.innerHTML = items.slice(0, shown).map(cardHtml).join('') +
            (rest > 0 ? '<div class="btn-row justify-content-center mt-2"><button type="button" class="btn btn-ghost" id="registration-more">Xem thêm ' +
                Math.min(PAGE, rest) + ' đơn (còn ' + rest + ')</button></div>' : '');
    }

    // Đổi bộ lọc thì về trang đầu; tự cập nhật (thời gian thực) thì giữ nguyên số đơn đang mở.
    function applyFilters() { shown = PAGE; render(); }

    function clearFilters() {
        document.getElementById('registration-status-filter').value = 'ALL';
        document.getElementById('registration-search').value = '';
        applyFilters();
    }

    async function load() {
        try {
            registrations = (await Api.get('/api/registrations/mine')).data || [];
            render();
        } catch (error) {
            root.innerHTML = '';
            Ui.showAlert(flash, 'danger', error.message || 'Không thể tải đơn đăng ký.');
        }
    }

    // ===== 4. Thao tác (gắn một lần trên khung danh sách, dùng cho mọi thẻ vẽ sau) =====

    // Chạy một thao tác ghi: khóa nút, báo kết quả, tải lại danh sách; lỗi thì mở lại nút.
    async function runAction(button, request, okText, failText) {
        button.disabled = true;
        try {
            var result = await request();
            Ui.showAlert(flash, 'success', result.message || okText);
            await load();
        } catch (error) {
            Ui.showAlert(flash, 'danger', error.message || failText);
            button.disabled = false;
        }
    }

    function onListClick(event) {
        var button = event.target.closest('button');
        if (!button || !root.contains(button)) return;
        if (button.id === 'registration-more') { shown += PAGE; render(); return; }
        if (button.id === 'clear-registration-filters') { clearFilters(); return; }
        if (button.dataset.acceptOffer) {
            runAction(button, function () {
                return Api.post('/api/registrations/' + button.dataset.acceptOffer + '/waitlist-confirmation', {});
            }, 'Đã xác nhận suất.', 'Không thể xác nhận suất.');
            return;
        }
        if (button.dataset.withdraw) withdraw(button);
    }

    async function withdraw(button) {
        var id = Number(button.dataset.withdraw);
        var reg = registrations.find(function (r) { return Number(r.registrationId) === id; }) || {};
        if (!(await window.etomsConfirm(withdrawWarning(reg), { title: 'Rút đơn đăng ký', okText: 'Vẫn rút đơn' }))) return;
        runAction(button, function () { return Api.post('/api/registrations/' + id + '/withdraw', {}); }, 'Đã rút đơn.', 'Không thể rút đơn.');
    }

    function onProofSubmit(event) {
        var form = event.target.closest('.payment-proof-form');
        if (!form) return;
        event.preventDefault();
        var file = form.elements.file.files[0];
        if (!file) return;
        var body = new FormData();
        body.append('file', file);
        runAction(form.querySelector('[type="submit"]'), function () {
            return Api.postForm('/api/registrations/' + form.dataset.registrationId + '/payment-proof', body);
        }, 'Đã tải biên lai.', 'Không thể tải biên lai.');
    }

    // ===== 5. Khởi động =====
    document.addEventListener('DOMContentLoaded', async function () {
        var me = await Ui.requireAuth(['PLAYER']);
        if (!me) return;

        document.getElementById('registration-status-filter').addEventListener('change', applyFilters);
        document.getElementById('registration-search').addEventListener('input', applyFilters);
        root.addEventListener('click', onListClick);
        root.addEventListener('submit', onProofSubmit);
        await load();
        // Thời gian thực: BTC duyệt / từ chối, đội trên rút đơn (mình lên hạng chờ hoặc được mời nhận suất), biên lai được
        // đối soát… thì danh sách tự cập nhật. Chủ đề theo tên lớp thực thể: Registration → 'registration:*' (trước 23/12
        // nghe nhầm 'tournamentregistration:*' nên trang không bao giờ tự đổi). Đang chọn dở tệp biên lai thì chờ.
        if (window.EtomsLive) EtomsLive.watch(['registration:*', 'paymentrecord:*'], load, { guard: root });
    });
})();
