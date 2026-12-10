// Áp dụng chế độ sáng/tối TRƯỚC khi CSS tải xong, tránh nháy sai màu (FOUC).
// Mặc định tối (bản sắc ETOMS) — chỉ đổi sang sáng nếu người dùng đã tự chọn trước đó.
// Nạp bằng <script> thường (không defer/async) trong <head>, TRƯỚC thẻ <link> site.css.
// Giao diện v3 (10/12): Tabler đọc data-bs-theme — giữ nó luôn khớp data-theme (nút #theme-toggle chỉ đổi data-theme).
(function () {
    var root = document.documentElement;
    try {
        if (localStorage.getItem('etoms-theme') === 'light') {
            root.setAttribute('data-theme', 'light');
        }
    } catch (e) {}
    function syncBs() {
        var mode = root.getAttribute('data-theme') === 'light' ? 'light' : 'dark';
        if (root.getAttribute('data-bs-theme') !== mode) root.setAttribute('data-bs-theme', mode);
    }
    syncBs();
    if (window.MutationObserver) new MutationObserver(syncBs).observe(root, { attributes: true, attributeFilter: ['data-theme'] });

    // Hiệu ứng mở trang (motion.js, nạp cuối trang): ẩn sẵn nội dung chính để không "hiện – tắt – hiện lại".
    // motion.js gỡ lớp này ngay khi bắt đầu hiệu ứng; lưới an toàn: tự gỡ sau 1,5 giây dù script nào lỗi.
    try {
        if (!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches)) {
            root.classList.add('mt-pre');
            setTimeout(function () { root.classList.remove('mt-pre'); }, 1500);
        }
    } catch (e) {}
})();
