// ===== Bố cục sân khấu của khung đầu trang chủ (không cần WebGL) =====
// Nền đấu trường phủ toàn bộ chiều rộng; tâm sân khấu trong ảnh được đặt trùng cột giữa (màn rộng) hoặc khoảng dành cho cúp (màn hẹp).
// Chỉ đo cột giữa và kích thước khung, không đo chữ → đổi banner / đổi giải không làm cảnh tính lại.
// Nạp ngay sau khung đầu (không defer) để nền đứng đúng chỗ từ lần vẽ đầu tiên. home-hero3d.js dùng lại số đo này.
window.HeroStage = (function () {
    var hero = document.getElementById('heroCarousel');
    if (!hero) return null;
    var stage = document.getElementById('hero-stage'), bg = hero.querySelector('.hero-bg');
    var wide = window.matchMedia('(min-width: 1100px)'), phone = window.matchMedia('(max-width: 699.98px)');
    // l, r, cx, w: cột sân khấu theo px trong khung; top, h: dải ngang mà sân khấu (ảnh nền + canvas) chiếm
    var info = { wide: false, l: 0, r: 0, cx: 0, w: 0, top: 0, h: 0, bg: bg };
    function place() {
        var W = hero.clientWidth, H = hero.clientHeight, hr = hero.getBoundingClientRect(), r = stage.getBoundingClientRect();
        info.wide = wide.matches;
        info.l = r.left - hr.left; info.r = r.right - hr.left; info.w = r.width; info.cx = (info.l + info.r) / 2;
        info.top = info.wide ? 0 : Math.round(r.top - hr.top);
        info.h = info.wide ? H : Math.round(r.height);
        // Ảnh rộng (4:1) dựng cùng góc máy với cảnh 3D nên cao đúng bằng dải sân khấu; ảnh dọc cho điện thoại nhìn cao hơn 1,565 lần.
        var bh = phone.matches ? Math.max(info.h * 1.565, W / 0.643) : info.h;
        var bw = phone.matches ? bh * 0.6433 : Math.ceil(Math.max(bh * 4, 2 * Math.max(info.cx, W - info.cx) + 80));
        var v = { '--stage-x': info.cx, '--stage-y': info.top + info.h / 2, '--bg-w': bw, '--bg-h': info.wide ? H : bh, '--stage-top': info.top, '--stage-h': info.h };
        for (var k in v) hero.style.setProperty(k, v[k].toFixed(1) + 'px');
        return info;
    }
    place();
    if ('ResizeObserver' in window) { var ro = new ResizeObserver(place); ro.observe(hero); ro.observe(stage); } else window.addEventListener('resize', place);
    return { place: place, info: info };
})();
