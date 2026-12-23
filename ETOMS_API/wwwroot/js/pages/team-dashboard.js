(function () {
    function action(href, icon, name, desc) {
        return '<div class="col"><a class="team-card h-100" href="' + href + '"><div class="top"><span class="team-logo">' + icon + '</span>' +
            '<div><div class="name">' + name + '</div><div class="tag">' + desc + '</div></div></div>' +
            '<div class="meta"><span class="btn btn-ghost btn-sm">Mở →</span></div></a></div>';
    }

    function render(d) {
        var root = document.getElementById('dash-root');
        var logo = d.logoUrl
            ? '<img class="logo-big" style="width:84px;height:84px" src="' + Ui.escapeHtml(d.logoUrl) + '" alt="Logo ' + Ui.escapeHtml(d.name) + '" />'
            : '<span class="logo-big" style="width:84px;height:84px;font-size:1.9rem">' + Ui.escapeHtml(d.tag && d.tag.length > 0 ? d.tag.substring(0, 1) : '?') + '</span>';

        var underStrengthAlert = d.isUnderStrength
            ? '<div class="alert" style="background:rgba(246,167,35,.1);border:1px solid rgba(246,167,35,.3);color:var(--warn);margin-top:20px">' +
              '⚠ Đội đang <strong>thiếu người chính thức</strong>: hiện ' + d.starterCount + '/' + d.maxStarters + ' theo luật ' + Ui.escapeHtml(d.gameTitle) + '. Hãy tuyển thêm hoặc dùng mã mời.</div>'
            : '';

        // Đơn ứng tuyển thì đội trưởng duyệt; lời mời đội đã gửi thì chờ tuyển thủ trả lời (đội trưởng chỉ hủy được).
        var applications = d.pendingApplicationCount || 0;
        var invitations = d.pendingCount - applications;
        var rosterLink = '/team/roster.html?id=' + d.teamId;
        var pendingBanner = applications > 0
            ? '<div class="pending-banner">⏳ Có <b>' + applications + ' đơn ứng tuyển</b> đang chờ bạn duyệt. ' +
              '<a href="' + rosterLink + '" style="color:var(--warn);text-decoration:underline;margin-left:4px">Xem &amp; duyệt ngay →</a></div>'
            : invitations > 0
            ? '<div class="pending-banner">✉ Đã gửi <b>' + invitations + ' lời mời</b>, đang chờ tuyển thủ chấp nhận. ' +
              '<a href="' + rosterLink + '" style="color:var(--warn);text-decoration:underline;margin-left:4px">Xem đội hình →</a></div>'
            : '';

        var membersHtml = '<div class="row g-3">';
        d.members.forEach(function (m) {
            membersHtml +=
                '<div class="col-12 col-md-6"><div class="member-card' + (m.isCaptain ? ' cap' : '') + '">' +
                '<span class="av">' + Ui.avatarInner(m.avatarUrl, m.fullName) + '</span>' +
                '<div class="grow"><div class="nm">' + Ui.escapeHtml(m.fullName) + '</div><div class="rl">' + Ui.escapeHtml(m.roleLabel) + '</div></div>' +
                (m.isCaptain ? '<span class="badge badge-gold">Đội trưởng</span>' : '') +
                '</div></div>';
        });
        membersHtml += '</div>';

        root.innerHTML =
            '<div class="card-etoms"><div class="body"><div class="team-hero">' + logo +
            '<div style="flex:1;min-width:240px"><h1 style="font-size:1.6rem">' + Ui.escapeHtml(d.name) + ' <span class="text-muted-etoms fw-bold">[' + Ui.escapeHtml(d.tag) + ']</span></h1>' +
            '<div class="sub"><span>' + Ui.escapeHtml(d.gameTitle) + '</span>' + (d.status === 'ACTIVE' ? '<span class="badge badge-active">Đang hoạt động</span>' : '') + '</div></div>' +
            '<a class="btn btn-ghost" href="/team/details.html?id=' + d.teamId + '">Xem hồ sơ công khai</a>' +
            '</div></div></div>' + // đóng .team-hero, .body VÀ .card-etoms (thiếu thẻ đóng làm phần dưới dính sát viền thẻ)
            underStrengthAlert +
            '<div class="row row-cols-2 row-cols-md-3 row-cols-xl-5 g-3 my-4">' +
            '<div class="col"><div class="stat-card h-100"><div class="label">Sĩ số đội</div><div class="num' + (d.isUnderStrength ? '' : ' accent') + '">' + d.activeMemberCount + '/' + d.capacity + '</div><div class="sub">' + d.starterCount + ' chính thức · ' + d.subCount + ' dự bị</div></div></div>' +
            '<div class="col"><div class="stat-card h-100"><div class="label">Giải đang tham gia</div><div class="num">' + d.tournamentCount + '</div><div class="sub">giải đã/đang đăng ký</div></div></div>' +
            '<div class="col"><div class="stat-card h-100"><div class="label">Thẻ phạt</div><div class="num" style="' + (d.penaltyCount > 0 ? 'color:var(--danger)' : '') + '">' + d.penaltyCount + '</div><div class="sub">còn hiệu lực</div></div></div>' +
            '<div class="col"><div class="stat-card h-100"><div class="label">Đơn chờ duyệt</div><div class="num" style="' + (applications > 0 ? 'color:var(--warn)' : '') + '">' + applications + '</div><div class="sub">' + (invitations > 0 ? invitations + ' lời mời chờ trả lời' : 'đơn ứng tuyển') + '</div></div></div>' +
            '<div class="col"><div class="stat-card h-100"><div class="label">Sức chứa theo luật</div><div class="num" style="font-size:1.4rem;margin-top:12px">' + d.capacity + '</div><div class="sub">' + d.maxStarters + ' chính + ' + d.maxSubstitutes + ' dự bị</div></div></div>' +
            '</div>' +
            pendingBanner +
            '<div class="section-title">Trận sắp tới</div>' +
            '<div class="section-sub">Điểm danh trước giờ đấu 30 phút; khi hai đội đã điểm danh, phòng chờ trận mở để trao đổi mã phòng với đội bạn và Ban tổ chức.</div>' +
            '<div id="team-matches"></div>' +
            '<div class="section-title">Thao tác quản trị</div>' +
            '<div class="section-sub">Các chức năng điều hành đội.</div>' +
            // 3 ô thao tác cùng một khuôn (chuyển quyền đội trưởng nằm trong Quản lý đội hình): phần chân (nút) luôn nằm đáy ô và cùng cỡ nút, nên thẳng hàng dù chữ dài/ngắn.
            '<div class="row row-cols-1 row-cols-sm-2 row-cols-lg-3 g-3 dash-actions">' +
            action('/team/roster.html?id=' + d.teamId, 'R', 'Quản lý đội hình', 'Xếp đội hình, đổi đội trưởng') +
            action('/team/invites.html?id=' + d.teamId, 'M', 'Mã mời', 'Tạo link/mã mời thành viên') +
            '<div class="col"><div class="team-card h-100"><div class="top"><span class="team-logo">G</span><div><div class="name">Giải tán đội</div><div class="tag">Đội ngừng hoạt động, vẫn giữ lịch sử thi đấu</div></div></div>' +
            '<div class="meta"><button type="button" class="btn btn-ghost btn-sm dash-danger" id="disband-btn">Giải tán đội</button></div></div></div>' +
            '</div>' +
            '<div class="section-title">Thành viên (' + d.activeMemberCount + ')</div>' +
            '<div class="section-sub">Đội hình hiện tại của đội.</div>' +
            membersHtml +
            '<div class="btn-row mt-4"><a class="btn btn-ghost" href="/team/index.html">← Về danh sách đội</a></div>';

        if (window.TeamMatches) TeamMatches.load(document.getElementById('team-matches'), d.teamId, true);

        document.getElementById('disband-btn').addEventListener('click', async function () {
            var ok = await window.etomsConfirm('Giải tán đội ' + d.name + '? Hành động này không thể hoàn tác.');
            if (!ok) return;
            try {
                var res = await Api.del('/api/teams/' + d.teamId);
                Ui.setFlash(res.message, 'success');
                location.href = '/team/index.html';
            } catch (err) {
                Ui.showAlert(document.getElementById('flash'), 'danger', err.message);
            }
        });
    }

    document.addEventListener('DOMContentLoaded', async function () {
        Ui.consumeFlash(document.getElementById('flash'));
        var id = Ui.qsInt('id');
        var root = document.getElementById('dash-root');
        if (!id) { root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Thiếu mã đội</h3></div></div>'; return; }

        var me = await Ui.requireAuth();
        if (!me) return;

        // quiet: làm mới ngầm khi dữ liệu đội đổi ở nơi khác (thời gian thực 04/12) — lỗi mạng thoáng qua thì giữ nội dung đang hiện.
        async function load(quiet) {
            try {
                var d = await Api.get('/api/teams/' + id + '/dashboard');
                render(d);
            } catch (err) {
                if (quiet && err.status !== 403 && err.status !== 404) return;
                if (err.status === 403) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Bạn không phải đội trưởng đội này</h3></div></div>';
                else if (err.status === 404) root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không tìm thấy đội</h3></div></div>';
                else root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Có lỗi xảy ra</h3><p>' + Ui.escapeHtml(err.message) + '</p></div></div>';
            }
        }
        await load();
        if (window.EtomsLive) EtomsLive.watch(null, function () { return load(true); });
    });
})();
