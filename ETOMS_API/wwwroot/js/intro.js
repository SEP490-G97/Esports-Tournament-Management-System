// Màn mở đầu ETOMS (trang chủ) — phần lõi, nạp NGAY sau khung #etoms-intro (không chờ thư viện nào):
// thanh tiến trình theo tài nguyên thật, nút "Bỏ qua", đóng màn. Cảnh 3D (js/intro3d.js, cần Three.js) gắn vào sau qua EtomsIntro.attach().
// Chỉ chạy khi <head> đã gắn html.intro-on (lần đầu trong phiên, hoặc ?intro=1). Three.js tới muộn thì vẫn đóng đúng hạn, không đợi 3D.
(function () {
    var root = document.documentElement;
    var box = document.getElementById('etoms-intro');
    if (!box) return;
    if (!root.classList.contains('intro-on')) { box.remove(); return; }
    clearTimeout(window.__eiSafe);
    try { sessionStorage.setItem('etoms-intro', '1'); } catch (e) { }
    if (/[?&]intro=1/.test(location.search)) {   // bỏ ?intro=1 khỏi địa chỉ: tải lại trang không phát lại
        var q = location.search.replace(/([?&])intro=1(&|$)/, '$1').replace(/[?&]$/, '');
        try { history.replaceState(history.state, '', location.pathname + q + location.hash); } catch (e) { }
    }

    var pctEl = box.querySelector('.ei-pct'), barEl = box.querySelector('.ei-bar i');
    var MIN_MS = 1500, MAX_MS = 3500;   // tính từ lúc bắt đầu tải trang

    // Tài nguyên thiết yếu của khung đầu trang. Phông chữ và số liệu có ngưỡng chờ riêng.
    var tasks = { fonts: [2, 0], hero: [3, 0], three: [4, 0], data: [2, 0], dom: [1, 0] };
    function done(k) { if (tasks[k]) tasks[k][1] = 1; }
    function real() { var a = 0, b = 0; for (var k in tasks) { a += tasks[k][0] * tasks[k][1]; b += tasks[k][0]; } return a / b; }

    if (document.fonts && document.fonts.ready) document.fonts.ready.then(function () { done('fonts'); }, function () { done('fonts'); });
    else done('fonts');
    setTimeout(function () { done('fonts'); }, 1500);
    setTimeout(function () { done('data'); }, 2500);
    var himg = new Image();
    himg.onload = himg.onerror = function () { done('hero'); };
    himg.src = window.innerWidth < 700 ? "/images/hero-arena-1-m.webp?v=1" : "/images/hero-arena-1.webp?v=1";
    // Khung số liệu nằm phía dưới trong trang: chờ trình duyệt dựng tới rồi theo dõi lúc số liệu thật được ghi vào
    var poll = setInterval(function () {
        var stats = document.getElementById('hero-stats');
        if (!stats) return;
        clearInterval(poll);
        if (!('MutationObserver' in window)) { done('data'); return; }
        var mo = new MutationObserver(function () { done('data'); mo.disconnect(); });
        mo.observe(stats, { childList: true, subtree: true, characterData: true });
    }, 40);
    document.addEventListener('readystatechange', function () { if (document.readyState !== 'loading') done('dom'); });

    var gl = null, shown = 0, finished = false, raf = 0, last = performance.now();
    function tick() {
        raf = requestAnimationFrame(tick);
        var now = performance.now(), dt = Math.min((now - last) / 1000, 0.25);
        last = now;
        if (now > MAX_MS) for (var k in tasks) tasks[k][1] = 1;   // mạng chậm: không giữ người dùng lại
        var target = Math.min(real(), now / MIN_MS);              // không bao giờ vượt tiến trình thật
        shown += (target - shown) * (1 - Math.exp(-dt * 9));
        if (target >= 1 && shown > 0.985) shown = 1;
        pctEl.textContent = Math.round(shown * 100) + '%';
        barEl.style.transform = 'scaleX(' + shown.toFixed(3) + ')';
        if (gl) gl.progress(shown);
        if (shown >= 1) finish(false);
    }
    tick();

    function finish(fast) {
        if (finished) return;
        finished = true;
        cancelAnimationFrame(raf);
        pctEl.textContent = '100%';
        barEl.style.transform = 'scaleX(1)';
        var ms = fast ? 380 : 820;
        box.style.setProperty('--ei-out', ms + 'ms');
        box.classList.add('ei-out');
        if (gl) gl.exit(ms / 1000);
        setTimeout(function () {
            root.classList.remove('intro-on');
            box.remove();
            if (gl) { try { gl.dispose(); } catch (e) { } }
            document.removeEventListener('keydown', onKey);
            try { window.dispatchEvent(new Event('etoms:intro-done')); } catch (e) { }
        }, ms);
    }
    box.querySelector('.ei-skip').addEventListener('click', function () { finish(true); });
    function onKey(e) { if (e.key === 'Escape') finish(true); }
    document.addEventListener('keydown', onKey);

    window.EtomsIntro = {
        running: function () { return !finished; },
        attach: function (api) {   // cảnh 3D sẵn sàng (đã có ảnh logo)
            if (finished) { try { api.dispose(); } catch (e) { } return; }
            gl = api; box.classList.add('ei-gl'); done('three');
        },
        fail: function () { done('three'); }   // không có WebGL / Three.js: giữ logo 2D
    };
})();
