(function () {
    function pad2(n) { return String(n).padStart(2, '0'); }
    function fmtDateShort(iso) {
        var d = new Date(/Z$|[+-]\d\d:\d\d$/.test(iso) ? iso : iso + 'Z'); // máy chủ trả giờ UTC không kèm Z
        return pad2(d.getDate()) + '/' + pad2(d.getMonth() + 1) + ' ' + pad2(d.getHours()) + ':' + pad2(d.getMinutes());
    }
    function reasonLabel(r) {
        return r === 'FLAGGED' ? 'Bị cắm cờ' : r === 'CONFLICTING_REPORT' ? 'Báo cáo lệch nhau' : 'Hết hạn báo cáo';
    }

    function render(list) {
        var root = document.getElementById('disputes-root');
        if (!list.length) {
            root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Không có tranh chấp nào</h3><p>Hàng đợi của bạn đang trống.</p></div></div>';
            return;
        }
        // Hàng đợi dài: tìm theo đội/giải + phân trang 10 tranh chấp (góp ý 27/11).
        Ui.listPager(root, {
            items: list, pageSize: 10, listClass: 'd-grid gap-3', placeholder: 'Tìm tranh chấp theo đội, tên giải...',
            text: function (d) { return d.teamAName + ' ' + d.teamBName + ' ' + d.tournamentName + ' ' + reasonLabel(d.openReason); },
            render: disputeCard
        });
    }

    function disputeCard(d) {
            return '<a href="/result/dispute.html?id=' + d.disputeId + '" class="card-etoms d-block" style="color:inherit">' +
                '<div class="body d-flex flex-wrap justify-content-between align-items-center gap-3" style="padding:18px 22px">' +
                '<div><div class="fw-800">' + Ui.escapeHtml(d.teamAName) + ' vs ' + Ui.escapeHtml(d.teamBName) + '</div>' +
                '<div style="color:var(--muted);font-size:.86rem;margin-top:2px">' + Ui.escapeHtml(d.tournamentName) + '</div></div>' +
                '<div class="d-flex flex-wrap gap-2 align-items-center">' +
                '<span class="badge ' + (d.openReason === 'REPORT_TIMEOUT' ? 'badge-gold' : 'badge-danger') + '">' + reasonLabel(d.openReason) + '</span>' +
                '<span class="badge ' + (d.status === 'UNDER_REVIEW' ? 'badge-active' : 'badge-soft') + '">' + (d.status === 'UNDER_REVIEW' ? 'Đang xem xét' : 'Mới mở') + '</span>' +
                '<span class="text-muted-2 text-small">' + fmtDateShort(d.openedAt) + '</span>' +
                '</div></div></a>';
    }

    document.addEventListener('DOMContentLoaded', async function () {
        var root = document.getElementById('disputes-root');
        var me = await Ui.requireAuth();
        if (!me) return;
        // quiet: làm mới ngầm khi dữ liệu đổi ở nơi khác (thời gian thực 04/12) — lỗi thoáng qua thì giữ nội dung đang hiện.
        async function load(quiet) {
            try {
                var list = await Api.get('/api/disputes');
                render(list);
            } catch (err) {
                if (quiet && err.status !== 403 && err.status !== 404) return;
                root.innerHTML = '<div class="card-etoms"><div class="empty"><h3>Có lỗi xảy ra</h3><p>' + Ui.escapeHtml(err.message) + '</p></div></div>';
            }
        }
        await load();
        if (window.EtomsLive) EtomsLive.watch(['dispute:*'], function () { return load(true); });
    });
})();
