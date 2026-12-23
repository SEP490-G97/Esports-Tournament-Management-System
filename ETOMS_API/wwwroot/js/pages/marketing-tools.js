(function () {
    var STATUS_LABELS = { DRAFT: 'Bản nháp', PUBLISHED: 'Sắp diễn ra', ONGOING: 'Đang diễn ra', COMPLETED: 'Đã kết thúc', CANCELLED: 'Đã hủy' };
    var tournamentSelect = document.getElementById('marketing-tournament');
    var affiliateSelect = document.getElementById('qr-affiliate-code');
    var flash = document.getElementById('marketing-flash');
    var links = [];

    function showFailure(error) {
        Ui.showAlert(flash, 'danger', (error && error.message) || 'Không thể thực hiện thao tác.');
    }

    function selectedTournamentId() {
        return Number(tournamentSelect.value);
    }

    function codeQuery(code) {
        return code ? '?code=' + encodeURIComponent(code) : '';
    }

    function renderLinks() {
        var body = document.getElementById('affiliate-list');
        var picked = affiliateSelect.value;   // giữ mã cộng tác viên đang gắn vào QR khi vẽ lại (tự cập nhật / tạo link mới)
        var options = ['<option value="">Link của ban tổ chức</option>'];
        links.forEach(function (link) {
            options.push('<option value="' + Ui.escapeHtml(link.code) + '">' +
                Ui.escapeHtml(link.label) + ' · ' + Ui.escapeHtml(link.code) + '</option>');
        });
        affiliateSelect.innerHTML = options.join('');
        if (picked && links.some(function (l) { return l.code === picked; })) affiliateSelect.value = picked;
        body.innerHTML = links.length ? links.map(function (link) {
            return '<tr><td>' + Ui.escapeHtml(link.label) + '<br><small>' + Ui.escapeHtml(link.code) + '</small></td>' +
                '<td>' + link.visitCount + '</td><td>' + link.successfulRegistrations + '</td>' +
                '<td><button class="btn btn-ghost btn-sm copy-link" type="button" data-url="' +
                Ui.escapeHtml(link.shareUrl) + '">Sao chép</button></td></tr>';
        }).join('') : '<tr><td colspan="4">Chưa có liên kết cộng tác viên.</td></tr>';
        body.querySelectorAll('.copy-link').forEach(function (button) {
            button.addEventListener('click', async function () {
                try {
                    await navigator.clipboard.writeText(button.dataset.url);
                    Ui.showAlert(flash, 'success', 'Đã sao chép liên kết.');
                } catch (_) {
                    // Trình duyệt chặn clipboard (vd trang không chạy HTTPS): hiện liên kết để người dùng tự chép.
                    await window.etomsPrompt('Không tự sao chép được. Hãy chọn và sao chép liên kết dưới đây:', {
                        title: 'Sao chép liên kết', defaultValue: button.dataset.url, required: false,
                        multiline: false, maxLength: 2000, okText: 'Đóng'
                    });
                }
            });
        });
    }

    // 12/12: máy chủ chỉ tạo QR / bộ ảnh cho giải đã công khai (giải nháp chưa có trang giới thiệu để QR dẫn tới).
    // Trước đây giải nháp hiện ảnh vỡ; nay báo rõ lý do + đường tới trang quản lý giải để xuất bản.
    var statusById = {};
    function qrState(html) {
        var st = document.getElementById('qr-state');
        st.innerHTML = html || '';
        st.hidden = !html;
    }
    function setAssetsEnabled(on) {
        ['download-qr', 'asset-square', 'asset-story', 'asset-landscape', 'asset-logo', 'asset-avatar-frame'].forEach(function (id) {
            var a = document.getElementById(id);
            if (!a) return;
            a.classList.toggle('disabled', !on);
            if (on) { a.removeAttribute('aria-disabled'); a.removeAttribute('tabindex'); }
            else { a.setAttribute('aria-disabled', 'true'); a.setAttribute('tabindex', '-1'); a.removeAttribute('href'); }
        });
    }

    function updateAssetLinks() {
        var tournamentId = selectedTournamentId();
        var code = affiliateSelect.value;
        var query = codeQuery(code);
        var qr = document.getElementById('marketing-qr');
        var frame = document.getElementById('qr-frame');
        var download = document.getElementById('download-qr');
        if (!tournamentId) return;
        if (statusById[tournamentId] === 'DRAFT') {
            qr.removeAttribute('src'); qr.hidden = true; frame.hidden = true;
            download.hidden = false;
            setAssetsEnabled(false);
            qrState('<i class="ti ti-file-pencil" aria-hidden="true"></i><div><b>Giải đang là bản nháp</b>' +
                '<span>Mã QR và bộ ảnh truyền thông chỉ tạo được sau khi giải được xuất bản, vì giải nháp chưa có trang giới thiệu công khai.</span>' +
                '<a class="btn btn-primary btn-sm" href="/tournament/manage.html?id=' + tournamentId + '">Mở trang quản lý giải</a></div>');
            return;
        }
        setAssetsEnabled(true);
        var qrUrl = '/api/marketing/tournaments/' + tournamentId + '/qr.svg' + query;
        frame.hidden = false; frame.classList.add('is-loading');
        qrState('');
        qr.onload = function () { frame.classList.remove('is-loading'); qr.hidden = false; };
        qr.onerror = function () {
            frame.classList.remove('is-loading'); frame.hidden = true; qr.hidden = true;
            qrState('<i class="ti ti-qrcode-off" aria-hidden="true"></i><div><b>Không tạo được mã QR</b>' +
                '<span>Máy chủ chưa trả về mã QR cho giải này. Hãy tải lại trang hoặc chọn lại giải.</span></div>');
        };
        qr.src = qrUrl;
        download.href = qrUrl;
        download.download = 'etoms-qr-' + tournamentId + (code ? '-' + code : '') + '.svg';
        download.hidden = false;
        ['square', 'story', 'landscape', 'logo', 'avatar-frame'].forEach(function (format) {
            var link = document.getElementById('asset-' + format);
            link.href = '/api/marketing/tournaments/' + tournamentId + '/materials/' + format + '.svg' + query;
            link.download = 'etoms-' + format + '-' + tournamentId + '.svg';
        });
    }

    // quiet = lần tự cập nhật: lỗi thì giữ bảng cũ, không hiện thông báo đỏ.
    async function loadLinks(quiet) {
        var tournamentId = selectedTournamentId();
        if (!tournamentId) return;
        try {
            var response = await Api.get('/api/marketing/tournaments/' + tournamentId + '/affiliate-links');
            if (tournamentId !== selectedTournamentId()) return;   // người dùng vừa đổi giải trong lúc chờ
            links = response.data || [];
            renderLinks();
            updateAssetLinks();
        } catch (error) {
            if (quiet === true) return;
            showFailure(error);
            links = [];
            renderLinks();
        }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        var me = await Ui.requireAuth(['ORGANIZER']);
        if (!me) return;

        try {
            var response = await Api.get('/api/marketing/mine/tournaments');
            var tournaments = response.data || [];
            tournamentSelect.innerHTML = tournaments.length
                ? tournaments.map(function (item) {
                    statusById[item.tournamentId] = item.status;
                    return '<option value="' + item.tournamentId + '">' +
                        Ui.escapeHtml(item.name) + ' · ' + Ui.escapeHtml(STATUS_LABELS[item.status] || item.status) + '</option>';
                }).join('')
                : '<option value="">Tài khoản hiện không quản lý giải nào</option>';
            if (!tournaments.length) return;
            await loadLinks();
            // Thời gian thực: có người mở link cộng tác viên (lượt xem) hoặc đăng ký qua link (đơn thành công) → bảng tự đổi.
            if (window.EtomsLive) EtomsLive.watch(['promotionlink:*', 'registration:*'], function () { return loadLinks(true); });
        } catch (error) {
            showFailure(error);
            tournamentSelect.innerHTML = '<option value="">Không thể tải giải đấu</option>';
        }
    });

    tournamentSelect.addEventListener('change', function () { loadLinks(); });
    affiliateSelect.addEventListener('change', updateAssetLinks);
    document.getElementById('affiliate-form').addEventListener('submit', async function (event) {
        event.preventDefault();
        var label = document.getElementById('affiliate-label').value.trim();
        if (!label || !selectedTournamentId()) return;
        var submit = event.currentTarget.querySelector('[type="submit"]');
        if (submit.disabled) return;
        submit.disabled = true;   // bấm đúp không tạo hai link cùng tên
        try {
            await Api.post('/api/marketing/tournaments/' + selectedTournamentId() + '/affiliate-links', { label: label });
            document.getElementById('affiliate-label').value = '';
            Ui.showAlert(flash, 'success', 'Đã tạo liên kết cộng tác viên.');
            await loadLinks();
        } catch (error) {
            showFailure(error);
        } finally {
            submit.disabled = false;
        }
    });
})();
