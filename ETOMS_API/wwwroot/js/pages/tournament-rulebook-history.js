(function () {
    var tournamentId = null;

    function showEmpty(title, message) {
        document.getElementById('history-root').innerHTML =
            '<div class="card-etoms"><div class="empty"><h3>' + Ui.escapeHtml(title) + '</h3>' +
            '<p>' + Ui.escapeHtml(message) + '</p></div></div>';
    }

    // Server trả giờ UTC không kèm múi giờ.
    function formatTime(value) {
        if (!value) return '';
        var date = new Date(/Z$/.test(value) ? value : value + 'Z');
        return Ui.fmtDateTime(date);
    }

    function versionLabel(v) {
        var label = 'Phiên bản ' + v.version + (v.isCurrent ? ' (hiện hành)' : '');
        return v.savedAt ? label + ' · ' + formatTime(v.savedAt) : label;
    }

    function selectHtml(id, versions, selected) {
        var options = versions.map(function (v) {
            return '<option value="' + v.version + '"' + (v.version === selected ? ' selected' : '') + '>' + Ui.escapeHtml(versionLabel(v)) + '</option>';
        }).join('');
        return '<select id="' + id + '" class="select">' + options + '</select>';
    }

    // Content đã được server lọc nên gán thẳng vào innerHTML.
    async function loadInto(targetId, version) {
        var target = document.getElementById(targetId);
        try {
            var rulebook = await Api.get('/api/tournaments/' + tournamentId + '/rulebook?version=' + version);
            target.innerHTML = rulebook.content || '<p>Phiên bản này chưa có nội dung.</p>';
        } catch (err) {
            target.textContent = err.message;
        }
        buildToc(target);
    }

    // Mục lục theo các tiêu đề của thể lệ: nội dung hiện đủ chiều dài (không khung cuộn riêng),
    // mục lục dính bên phải để nhảy nhanh tới mục cần đọc; mục đang đọc được tô sáng.
    var tocObserver = null;
    function buildToc(content) {
        var toc = document.getElementById('rb-toc');
        if (!toc) return;
        var heads = Array.prototype.slice.call(content.querySelectorAll('h2, h3'));
        var layout = toc.parentElement;
        if (heads.length < 2) { toc.hidden = true; toc.innerHTML = ''; layout.classList.remove('has-toc'); return; }
        layout.classList.add('has-toc');
        heads.forEach(function (h, i) { h.id = 'muc-' + (i + 1); });
        toc.innerHTML = '<div class="rb-toc-title">Mục lục</div><div class="rb-progress" aria-hidden="true"><i id="rb-progress-bar"></i></div><ol>' + heads.map(function (h) {
            return '<li class="' + (h.tagName === 'H3' ? 'sub' : '') + '"><a href="#' + h.id + '">' + Ui.escapeHtml(h.textContent.trim()) + '</a></li>';
        }).join('') + '</ol><a class="rb-toc-top" href="#page-title">↑ Lên đầu trang</a>';
        // 12/12: nút sao chép liên kết tới từng mục (thêm SAU khi lấy chữ cho mục lục)
        heads.forEach(function (h) {
            var b = document.createElement('button');
            b.type = 'button';
            b.className = 'rb-anchor';
            b.title = 'Sao chép liên kết tới mục này';
            b.setAttribute('aria-label', 'Sao chép liên kết tới mục ' + h.textContent.trim());
            b.innerHTML = '<i class="ti ti-link" aria-hidden="true"></i>';
            b.addEventListener('click', function () {
                var url = location.origin + location.pathname + location.search + '#' + h.id;
                var ok = function () { b.classList.add('done'); b.innerHTML = '<i class="ti ti-check" aria-hidden="true"></i>'; setTimeout(function () { b.classList.remove('done'); b.innerHTML = '<i class="ti ti-link" aria-hidden="true"></i>'; }, 1800); };
                if (navigator.clipboard && window.isSecureContext) navigator.clipboard.writeText(url).then(ok, function () { history.replaceState(null, '', '#' + h.id); ok(); });
                else { history.replaceState(null, '', '#' + h.id); ok(); }
            });
            h.appendChild(b);
        });
        toc.hidden = false;
        if (tocObserver) tocObserver.disconnect();
        if ('IntersectionObserver' in window) {
            tocObserver = new IntersectionObserver(function (entries) {
                entries.forEach(function (en) {
                    if (!en.isIntersecting) return;
                    toc.querySelectorAll('a.active').forEach(function (a) { a.classList.remove('active'); });
                    var link = toc.querySelector('a[href="#' + en.target.id + '"]');
                    if (link) link.classList.add('active');
                });
            }, { rootMargin: '-15% 0px -70% 0px' });
            heads.forEach(function (h) { tocObserver.observe(h); });
        }
    }

    var scrollWired = false;
    function render(versions) {
        // Người xem đọc MỘT bản (bản hiện hành); chỉ khi có nhiều phiên bản mới hiện ô chọn để xem bản cũ.
        var newest = versions[0].version;
        document.getElementById('history-root').innerHTML =
            '<div class="rb-layout"><div class="card-etoms"><div class="body">' +
            '<div class="rb-tools">' + (versions.length > 1 ? '<div class="field rulebook-version-pick">' + selectHtml('version-right', versions, newest) + '</div>' : '<span></span>') +
            '<button type="button" class="btn btn-ghost btn-sm" id="rb-print"><i class="ti ti-printer" aria-hidden="true"></i>In thể lệ</button></div>' +
            '<div id="content-right" class="rulebook-content rb-page-content"></div></div></div>' +
            '<nav id="rb-toc" class="rb-toc" aria-label="Mục lục thể lệ" hidden></nav></div>';
        var right = document.getElementById('version-right');
        if (right) right.addEventListener('change', function () { loadInto('content-right', right.value); });
        document.getElementById('rb-print').addEventListener('click', function () { window.print(); });
        // Thanh tiến độ đọc trong mục lục: phần nội dung đã cuộn qua (gắn một lần — trang vẽ lại khi có phiên bản mới).
        if (scrollWired) { loadInto('content-right', newest); return; }
        scrollWired = true;
        var raf = 0;
        window.addEventListener('scroll', function () {
            if (raf) return;
            raf = requestAnimationFrame(function () {
                raf = 0;
                var bar = document.getElementById('rb-progress-bar'), c = document.getElementById('content-right');
                if (!bar || !c) return;
                var r = c.getBoundingClientRect(), span = Math.max(1, r.height - window.innerHeight * 0.6);
                bar.style.transform = 'scaleX(' + Math.min(1, Math.max(0, -r.top / span)).toFixed(3) + ')';
            });
        }, { passive: true });
        loadInto('content-right', newest);
    }

    document.addEventListener('DOMContentLoaded', async function () {
        tournamentId = Ui.qsInt('id');
        if (tournamentId === null) {
            showEmpty('Không xác định được giải đấu', 'Đường dẫn thiếu mã giải.');
            return;
        }

        await load();
        // Thời gian thực: BTC lưu phiên bản thể lệ mới → danh sách phiên bản và nội dung tự cập nhật.
        if (window.EtomsLive) EtomsLive.watch(null, load);
    });

    // Bản đang hiển thị (phiên bản mới nhất + file PDF): giải đổi việc khác (đơn, trận) thì không vẽ lại — người đọc giữ chỗ đang đọc.
    var shownKey = null;
    async function load() {
        try {
            var rulebook = await Api.get('/api/tournaments/' + tournamentId + '/rulebook');
            var versions = await Api.get('/api/tournaments/' + tournamentId + '/rulebook/versions');
            var key = (versions.length ? versions[0].version : 0) + '|' + versions.length + '|' + (rulebook.pdfUrl || '') + '|' + (rulebook.content ? 1 : 0);
            if (key === shownKey) return;
            shownKey = key;
            document.getElementById('page-title').textContent = 'Thể lệ ' + (/^giải\s/i.test(rulebook.tournamentName || '') ? '' : 'giải ') + rulebook.tournamentName;
            var pdf = Ui.safeUrl(rulebook.pdfUrl);
            // File PDF thể lệ (nếu Ban tổ chức tải lên) hiện ngay đầu trang.
            var pdfBar = pdf ? '<div class="card-etoms mb-3"><div class="body d-flex flex-wrap align-items-center justify-content-between gap-2">' +
                '<span>Thể lệ đầy đủ dạng file PDF</span><a class="btn btn-primary btn-sm" href="' + Ui.escapeHtml(pdf) + '" target="_blank" rel="noopener">Mở file PDF</a></div></div>' : '';
            if (!versions.length || (!rulebook.content && versions.length <= 1)) {
                if (pdf) { document.getElementById('history-root').innerHTML = pdfBar; return; }
                showEmpty('Giải chưa có thể lệ', 'Ban tổ chức chưa đăng thể lệ cho giải này.');
                return;
            }
            render(versions);
            if (pdfBar) document.getElementById('history-root').insertAdjacentHTML('afterbegin', pdfBar);
        } catch (err) {
            if (err.status === 404) showEmpty('Không tìm thấy giải đấu', 'Giải không tồn tại hoặc chưa được công khai.');
            else showEmpty('Không tải được thể lệ', err.message);
        }
    }
})();
