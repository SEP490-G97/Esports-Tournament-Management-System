(function () {
    var query = new URLSearchParams(location.search);
    var tournamentId = Number(query.get('tournamentId'));
    var affiliateCode = (query.get('ref') || '').trim().toUpperCase();
    var flash = document.getElementById('landing-flash');
    // API trả mã tiếng Anh (SINGLE_ELIMINATION, ONGOING…) — người xem trang chia sẻ phải thấy tiếng Việt.
    var FORMAT_LABEL = { SINGLE_ELIMINATION: 'Loại trực tiếp', DOUBLE_ELIMINATION: 'Loại kép', ROUND_ROBIN: 'Vòng tròn', HYBRID: 'Vòng bảng rồi loại trực tiếp' };
    var STATUS_LABEL = { DRAFT: 'Bản nháp', PUBLISHED: 'Sắp diễn ra', ONGOING: 'Đang diễn ra', COMPLETED: 'Đã kết thúc', CANCELLED: 'Đã hủy' };

    function formatDate(value) {
        return value ? Ui.fmtDateTime(value) : '—';
    }

    function safeExternalUrl(value) {
        if (!value) return null;
        try {
            var url = new URL(value, location.origin);
            return url.protocol === 'https:' || url.protocol === 'http:' ? url.href : null;
        } catch (_) {
            return null;
        }
    }

    var shown = null;   // giải đang hiển thị — nút Chia sẻ đọc từ đây (gắn sự kiện một lần, không gắn lại mỗi lần vẽ)

    // Nút "Chia sẻ giải": máy có hộp chia sẻ thì mở hộp, không thì sao chép liên kết.
    async function shareTournament() {
        if (!shown) return;
        var shareUrl = new URL('/share/tournaments/' + shown.tournamentId +
            (affiliateCode ? '?ref=' + encodeURIComponent(affiliateCode) : ''), location.origin).href;
        try {
            if (navigator.share) await navigator.share({ title: shown.name, text: shown.description || shown.name, url: shareUrl });
            else {
                await navigator.clipboard.writeText(shareUrl);
                Ui.showAlert(flash, 'success', 'Đã sao chép liên kết giải đấu.');
            }
        } catch (error) {
            if (error && error.name !== 'AbortError') {
                Ui.showAlert(flash, 'danger', 'Không thể chia sẻ liên kết trên thiết bị này.');
            }
        }
    }

    function setMeta(name, value, property) {
        var selector = property ? 'meta[property="' + name + '"]' : 'meta[name="' + name + '"]';
        var meta = document.querySelector(selector);
        if (!meta) {
            meta = document.createElement('meta');
            meta.setAttribute(property ? 'property' : 'name', name);
            document.head.appendChild(meta);
        }
        meta.content = value;
    }

    function addDetail(root, label, value) {
        var term = document.createElement('dt');
        term.className = 'col-sm-4';
        term.textContent = label;
        var description = document.createElement('dd');
        description.className = 'col-sm-8';
        description.textContent = value || 'Chưa công bố';
        root.append(term, description);
    }

    function render(data) {
        var name = data.name;
        document.title = name + ' · ETOMS';
        setMeta('description', data.description || ('Thông tin và đăng ký giải ' + name + ' trên ETOMS.'));
        setMeta('og:title', name + ' · ETOMS', true);
        setMeta('og:description', data.description || ('Đăng ký giải ' + name + ' trên ETOMS.'), true);
        var bannerUrl = safeExternalUrl(data.bannerUrl);
        if (bannerUrl) {
            var banner = document.getElementById('landing-banner');
            banner.src = bannerUrl;
            banner.alt = 'Ảnh giới thiệu giải ' + name;
            banner.hidden = false;
            setMeta('og:image', bannerUrl, true);
        }
        document.getElementById('landing-game').textContent = data.gameName + ' · ' + data.gameShortCode;
        document.getElementById('landing-name').textContent = name;
        document.getElementById('landing-description').textContent = data.description || 'Giải đấu đang cập nhật thông tin giới thiệu.';
        document.getElementById('landing-date').textContent = formatDate(data.startAt);
        document.getElementById('landing-capacity').textContent = data.registeredTeams + ' / ' + data.maxTeams + ' đội';
        document.getElementById('landing-fee').textContent = data.entryFee > 0
            ? new Intl.NumberFormat('vi-VN').format(data.entryFee) + ' ₫'
            : 'Miễn phí';
        document.getElementById('landing-prize').textContent = data.prizeStructure || 'Ban tổ chức chưa công bố giải thưởng.';
        var details = document.getElementById('landing-details');
        details.replaceChildren();   // render chạy lại khi tự cập nhật: xóa dòng cũ, không nhân đôi
        addDetail(details, 'Đơn vị tổ chức', data.organizingUnit);
        addDetail(details, 'Khu vực', data.region);
        addDetail(details, 'Thể thức', FORMAT_LABEL[data.format] || data.format);
        addDetail(details, 'Địa điểm', data.isOnline ? 'Thi đấu trực tuyến' : (data.venue || 'Chưa công bố'));
        addDetail(details, 'Hạn đăng ký', formatDate(data.regCloseAt));
        addDetail(details, 'Trạng thái', STATUS_LABEL[data.status] || data.status);
        var sponsorRoot = document.getElementById('landing-sponsors');
        if (!data.sponsors.length) {
            sponsorRoot.textContent = 'Chưa có thông tin nhà tài trợ.';
        } else {
            sponsorRoot.replaceChildren();
            // BR-SPN-01: cỡ logo theo hạng tài trợ của giải này.
            var TIER = { DIAMOND: ['Kim cương', 96], GOLD: ['Vàng', 72], SILVER: ['Bạc', 56], BRONZE: ['Đồng', 44], PARTNER: ['Đối tác', 36] };
            data.sponsors.forEach(function (sponsor) {
                var tier = TIER[sponsor.tier] || ['Đối tác', 36];
                var item = document.createElement('div');
                item.className = 'd-flex align-items-center gap-2 mb-2';
                // Bấm tên / logo: hộp chi tiết nhà tài trợ (website + các giải được tài trợ) — Ui.sponsorDetail.
                item.setAttribute('data-sponsor', sponsor.name);
                item.title = 'Xem chi tiết nhà tài trợ';
                var label = document.createElement('a');
                label.href = '#';
                label.textContent = sponsor.name + ' · Hạng ' + tier[0];
                var logoUrl = safeExternalUrl(sponsor.logoUrl);
                if (logoUrl) {
                    var image = document.createElement('img');
                    image.src = logoUrl;
                    image.alt = '';
                    image.width = tier[1];
                    image.height = tier[1];
                    image.style.objectFit = 'contain';
                    item.append(image);
                }
                item.append(label);
                sponsorRoot.append(item);
            });
        }
        var refQuery = affiliateCode ? '&ref=' + encodeURIComponent(affiliateCode) : '';
        var register = document.getElementById('landing-register');
        if (data.registrationOpen) {
            register.href = '/registration/register.html?tournamentId=' + data.tournamentId + refQuery;
            register.textContent = 'Đăng ký giải';
        } else {
            register.removeAttribute('href');
            register.textContent = 'Đăng ký chưa mở';
        }
        register.setAttribute('aria-disabled', data.registrationOpen ? 'false' : 'true');
        // Đổi được cả hai chiều: giải vừa mở đăng ký khi trang đang mở thì nút trở lại thành nút chính.
        register.classList.toggle('btn-primary', !!data.registrationOpen);
        register.classList.toggle('btn-ghost', !data.registrationOpen);
        document.getElementById('landing-qr').href =
            '/api/marketing/tournaments/' + data.tournamentId + '/qr.svg' +
            (affiliateCode ? '?code=' + encodeURIComponent(affiliateCode) : '');
        shown = { tournamentId: data.tournamentId, name: name, description: data.description };
        document.getElementById('landing-content').hidden = false;
    }

    document.addEventListener('DOMContentLoaded', async function () {
        document.getElementById('landing-share').addEventListener('click', shareTournament);
        if (!Number.isInteger(tournamentId) || tournamentId <= 0) {
            Ui.showAlert(flash, 'danger', 'Liên kết thiếu mã giải đấu hợp lệ.');
            return;
        }
        try {
            if (affiliateCode) {
                localStorage.setItem('etoms-affiliate-code:' + tournamentId, affiliateCode);
                await Api.post('/api/marketing/affiliate-links/' + encodeURIComponent(affiliateCode) + '/visit');
            }
            var response = await Api.get('/api/marketing/tournaments/' + tournamentId);
            render(response.data);
        } catch (error) {
            Ui.showAlert(flash, 'danger', (error && error.message) || 'Không thể tải thông tin giải đấu.');
            return;
        }
        // Thời gian thực: số đội đăng ký, trạng thái giải, nhà tài trợ đổi → trang giới thiệu tự cập nhật.
        if (window.EtomsLive) EtomsLive.watch(['tournament:' + tournamentId], async function () {
            try { render((await Api.get('/api/marketing/tournaments/' + tournamentId)).data); } catch (e) { }
        });
    });
})();
