// Bọc fetch() theo đúng envelope JSON của ApiControllerBase.FromResult():
//  - Thành công: { message, data? }
//  - Thất bại:   { message, fieldErrors: { Field: "msg" } }   (lỗi ném ra có .status/.message/.fieldErrors)
// Đăng nhập: JWT của auth.js (mọi trang phải nạp auth.js TRƯỚC api.js).
var Api = (function () {
    // Giảm gọi trùng (database ở xa, mỗi API tốn hàng trăm ms):
    //  - GET cùng URL đang chạy dở thì dùng chung 1 request.
    //  - Vài API "tôi là ai" được nhớ ngắn hạn trong trang (SHORT_CACHE_MS).
    //  - Mọi request ghi (POST/PUT/PATCH/DELETE) xoá hết bộ nhớ này để lần đọc sau lấy dữ liệu mới.
    // Mỗi nơi gọi nhận 1 bản JSON riêng nên sửa object trả về không ảnh hưởng nơi khác.
    var SHORT_CACHE_MS = 10000;
    var SHORT_CACHE = [/^\/api\/teams\/mine$/, /^\/api\/teams\/my-teams$/,/^\/api\/tournaments\/\d+\/publish-status$/];
    var shared = {};   // url -> { promise, at, keep }

    function sharedGet(url) {
        var now = Date.now();
        var hit = shared[url];
        if (hit && (hit.pending || (hit.keep && now - hit.at < SHORT_CACHE_MS))) return hit.promise;
        var entry = { pending: true, at: now, keep: SHORT_CACHE.some(function (re) { return re.test(url); }) };
        entry.promise = send('GET', url).then(function (r) {
            entry.pending = false; entry.at = Date.now();
            if (!entry.keep && shared[url] === entry) delete shared[url];
            return r;
        }, function (e) {
            if (shared[url] === entry) delete shared[url];
            throw e;
        });
        shared[url] = entry;
        return entry.promise;
    }

    // Chống bấm nhiều lần (áp cho MỌI trang, vì mọi thao tác ghi đều đi qua đây):
    //  1) Nút vừa bấm (hoặc nút gửi của form đang nhập) bị khóa tới khi server trả lời.
    //  2) Cùng một yêu cầu ghi JSON (cùng phương thức + URL + nội dung) đang chạy dở thì lần bấm sau dùng chung
    //     kết quả, không gửi thêm lần nữa. Gửi tệp (FormData) chỉ dùng cách 1.
    var writing = {};   // khóa yêu cầu ghi -> promise
    function lockTrigger() {
        var el = document.activeElement;
        if (!el || el === document.body || !el.closest) return null;
        var btn = el.closest('button, input[type=submit], input[type=button]');
        if (!btn && el.form) btn = el.form.querySelector('button[type=submit], input[type=submit], button:not([type])');
        if (!btn || btn.disabled) return null;
        btn.disabled = true;
        btn.setAttribute('aria-busy', 'true');
        return function () { btn.disabled = false; btn.removeAttribute('aria-busy'); };
    }
    function sendWrite(method, url, body, isForm) {
        var key = isForm ? null : method + ' ' + url + ' ' + (body === undefined || body === null ? '' : JSON.stringify(body));
        if (key && writing[key]) return writing[key];
        var unlock = lockTrigger();
        var p = send(method, url, body, isForm).finally(function () {
            if (key && writing[key] === p) delete writing[key];
            if (unlock) unlock();
        });
        if (key) writing[key] = p;
        return p;
    }

    // Máy chủ trả lỗi mà không kèm câu giải thích (403/404 rỗng, lỗi của proxy...): vẫn nói rõ lý do bằng tiếng Việt,
    // không để người dùng chỉ thấy "Lỗi 404".
    function statusMessage(status) {
        switch (status) {
            case 400: return 'Dữ liệu chưa hợp lệ. Vui lòng kiểm tra lại các ô đã nhập.';
            case 401: return 'Phiên đăng nhập đã hết, vui lòng đăng nhập lại.';
            case 403: return 'Bạn không có quyền thực hiện thao tác này.';
            case 404: return 'Không tìm thấy dữ liệu — có thể đã bị xóa hoặc đường dẫn không đúng.';
            case 405: case 415: return 'Yêu cầu gửi lên không đúng dạng. Vui lòng tải lại trang rồi thử lại.';
            case 409: return 'Dữ liệu vừa được thay đổi. Vui lòng tải lại trang rồi thử lại.';
            case 413: return 'Tệp hoặc dữ liệu gửi lên quá lớn.';
            case 429: return 'Bạn thao tác quá nhanh. Vui lòng đợi một lát rồi thử lại.';
            default: return status >= 500
                ? 'Hệ thống đang gặp sự cố. Vui lòng thử lại sau ít phút.'
                : 'Không thực hiện được yêu cầu (mã ' + status + ').';
        }
    }

    async function request(method, url, body, isForm) {
        var r;
        if (method === 'GET') {
            r = await sharedGet(url);
        } else {
            shared = {};
            r = await sendWrite(method, url, body, isForm);
            if (r.ok) { clearTabCache(); lastWrite = Date.now(); }
        }
        var json = null;
        if (r.text) {
            try { json = JSON.parse(r.text); } catch (e) { json = null; }
        }
        if (!r.ok) {
            throw {
                status: r.status,
                message: (json && typeof json.message === 'string' && json.message.trim()) || statusMessage(r.status),
                fieldErrors: (json && (json.fieldErrors || (json.errors))) || {}
            };
        }
        return json || {};
    }

    // Góp ý GVHD 30/11 "sang trang mới thì dữ liệu phải cập nhật luôn": ghi xong thì xoá bộ nhớ tạm trong tab
    // (số đội, vai trò đơn vị… ở menu tài khoản — layout.js) để trang kế tiếp đọc dữ liệu mới, không đợi hết hạn.
    var lastWrite = 0;   // lúc tab này ghi thành công gần nhất (layout.js: không tự tải lại vì chính thay đổi của mình)
    function clearTabCache() {
        try {
            for (var i = sessionStorage.length - 1; i >= 0; i--) {
                var k = sessionStorage.key(i);
                if (k && k.indexOf('etoms-cache:') === 0) sessionStorage.removeItem(k);
            }
        } catch (e) { }
    }

    async function send(method, url, body, isForm) {
        // cache: 'no-store' — trình duyệt không dùng bản JSON cũ đã lưu, luôn hỏi máy chủ.
        var opts = { method: method, credentials: 'same-origin', headers: {}, cache: 'no-store' };
        if (body !== undefined && body !== null) {
            if (isForm) {
                opts.body = body; // FormData — trình duyệt tự set Content-Type multipart boundary
            } else {
                opts.headers['Content-Type'] = 'application/json';
                opts.body = JSON.stringify(body);
            }
        }

        var res = await authedFetch(url, opts);
        return { ok: res.ok, status: res.status, text: await res.text() };
    }

    // Token JWT hết hạn trong vòng 30 giây tới (đọc "exp" trong phần giữa của token; đọc không được thì coi như còn hạn).
    function tokenExpiringSoon(token) {
        if (!token) return false;
        try {
            var part = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
            var exp = JSON.parse(atob(part + '==='.slice((part.length + 3) % 4))).exp;
            return typeof exp === 'number' && exp * 1000 < Date.now() + 30000;
        } catch (e) { return false; }
    }

    // fetch kèm JWT, tự làm mới token 1 lần khi 401. Trả Response thô (dùng chung cho JSON lẫn tệp).
    async function authedFetch(url, opts) {
        opts = opts || { method: 'GET', credentials: 'same-origin', headers: {} };
        var hasAuth = !!(window.Auth && Auth.getAccessToken);
        function attempt() {
            var headers = Object.assign({}, opts.headers);
            var token = hasAuth ? Auth.getAccessToken() : null;
            if (token) headers.Authorization = 'Bearer ' + token;
            return fetch(url, Object.assign({}, opts, { headers: headers }));
        }

        var res;
        // Tài khoản của tab bị đổi ở tab khác (auth.js): không gửi gì nữa, tránh thao tác nhầm danh nghĩa.
        if (hasAuth && Auth.isSwitched && Auth.isSwitched())
            throw { status: 409, message: 'Tài khoản của tab này vừa thay đổi ở tab khác. Hãy tải lại trang.', fieldErrors: {} };
        var hadSession = hasAuth && !!Auth.getAccessToken();
        var expired = false;
        try {
            // 23/12: trang công khai (trang trận, nhánh đấu, đội…) KHÔNG trả 401 khi token hết hạn — máy chủ coi như khách
            // và trả bản cho khách. Trang để mở quá 15 phút rồi tự cập nhật thì đội trưởng / trọng tài mất hết nút thao tác.
            // Nên token sắp hết hạn thì làm mới TRƯỚC khi gửi (làm mới hỏng thì gửi như cũ, máy chủ coi là khách).
            if (hasAuth && tokenExpiringSoon(Auth.getAccessToken())) {
                try { await Auth.refresh(); }
                catch (e) { if (e && e.switched) throw { status: 409, message: e.message, fieldErrors: {}, keep: true }; }
            }
            res = await attempt();
            // Token hết hạn (hoặc tab mới chưa có token nhưng còn cookie "ghi nhớ đăng nhập"):
            // làm mới 1 lần rồi gửi lại. Khách (tab chưa từng có token) làm mới hỏng thì trả nguyên 401 cho trang;
            // tab ĐANG đăng nhập mà phiên hết thật thì về màn đăng nhập (bên dưới).
            if (res.status === 401 && hasAuth) {
                var refreshed = false, failure = null;
                try { await Auth.refresh(); refreshed = true; } catch (e) { failure = e || {}; }
                if (refreshed) res = await attempt();
                else if (failure.switched) {
                    throw { status: 409, message: failure.message, fieldErrors: {}, keep: true };
                } else if (failure.status === 401 || failure.status === 403) {
                    // Phiên thật sự đã hết (hết hạn / bị thu hồi): góp ý 23/12 — phải về màn đăng nhập, không để tab
                    // vẫn hiện tên tài khoản mà thao tác thì bị từ chối.
                    Auth.setAccessToken(null);
                    expired = hadSession;
                }
                // Lỗi mạng / máy chủ khi làm mới: giữ nguyên phiên, trả 401 như cũ cho trang (lần sau làm mới lại).
            }
            if (res.status === 403 && hasAuth) {
                var banned = await res.clone().json().catch(function () { return {}; });
                if (banned.code === 'ACCOUNT_BANNED') {
                    try { sessionStorage.setItem('ban_info', JSON.stringify(banned)); } catch (e) {}
                    Auth.logout('/auth/login.html');
                }
            }
        } catch (e) {
            if (e && e.keep) throw e;
            throw { status: 0, message: 'Không kết nối được máy chủ. Vui lòng thử lại.', fieldErrors: {} };
        }
        if (expired) {
            try {
                sessionStorage.setItem('etoms-flash', JSON.stringify({ type: 'warning',
                    message: 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại để tiếp tục.' }));
            } catch (e) { }
            if (location.pathname !== '/auth/login.html')
                location.href = '/auth/login.html?returnUrl=' + encodeURIComponent(location.pathname + location.search);
            throw { status: 401, message: 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.', fieldErrors: {} };
        }
        return res;
    }

    // Tải tệp riêng tư (biên lai, giấy tờ) kèm token: link <a href="/api/..."> thường không gửi token.
    async function openFile(url, fileName) {
        var res = await authedFetch(url);
        if (!res.ok) {
            var json = await res.json().catch(function () { return null; });
            throw { status: res.status, message: (json && json.message) || (res.status === 401
                ? 'Phiên đăng nhập đã hết, vui lòng đăng nhập lại.' : 'Không mở được tệp.'), fieldErrors: {} };
        }
        var blob = await res.blob();
        var objectUrl = URL.createObjectURL(blob);
        // Ảnh/PDF mở tab mới để xem; trình duyệt chặn cửa sổ bật lên thì tải về thay thế.
        var viewer = /^(image\/|application\/pdf)/.test(blob.type) ? window.open(objectUrl, '_blank') : null;
        if (!viewer) {
            var a = document.createElement('a');
            a.href = objectUrl;
            a.download = fileName || 'tep-dinh-kem';
            document.body.appendChild(a);
            a.click();
            a.remove();
        }
        setTimeout(function () { URL.revokeObjectURL(objectUrl); }, 60000);
    }

    return {
        openFile: openFile,
        // fetch có JWT (tự làm mới token khi 401), trả Response thô — cho dữ liệu nhị phân như ảnh.
        fetchRaw: function (url, opts) { return authedFetch(url, opts); },
        clearCache: function () { shared = {}; },
        lastWriteAt: function () { return lastWrite; },
        get: function (url) { return request('GET', url); },
        post: function (url, body) { return request('POST', url, body, false); },
        patch: function (url, body) { return request('PATCH', url, body, false); },
        postForm: function (url, formData) { return request('POST', url, formData, true); },
        putForm: function (url, formData) { return request('PUT', url, formData, true); },
        put: function (url, body) { return request('PUT', url, body, false); },
        del: function (url, body) { return request('DELETE', url, body, false); }
    };
})();
