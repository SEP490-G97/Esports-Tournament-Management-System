(function () {
    const nativeFetch = window.fetch.bind(window);
    const API_BASE = '';
    const LOGIN_URL = '/auth/login.html';
    const TOKEN_KEY = 'etoms_access_token';
    const USER_KEY = 'user';
    const TAB_KEY = 'etoms_tab_id';

    // Hai kiểu phiên (góp ý 28/11):
    // - "Ghi nhớ đăng nhập": access token + người dùng ở localStorage, refresh token ở cookie chung "refresh_token"
    //   => dùng chung mọi tab, giữ khi mở lại trình duyệt (như trước).
    // - Không ghi nhớ: phiên RIÊNG của tab. Tab có mã riêng (sessionStorage, không chia sẻ sang tab khác); token +
    //   người dùng ở sessionStorage; mọi lần refresh/đăng xuất gửi header X-Etoms-Tab để máy chủ đọc đúng cookie
    //   "refresh_token_<mã tab>". Tab mới (kể cả mọi tab ẩn danh) chưa có mã => chưa đăng nhập; mỗi tab một tài khoản.
    // Refresh token dùng 1 lần (rotation), nên càng ít lần gọi /auth/refresh càng tốt — token còn hạn (15 phút) thì dùng thẳng.
    try { localStorage.removeItem('etoms_session_only'); document.cookie = 'etoms_alive=; path=/; max-age=0'; } catch { }   // dọn cờ của bản trước

    function tabId() { try { return sessionStorage.getItem(TAB_KEY) || null; } catch { return null; } }
    function store() { return tabId() ? sessionStorage : localStorage; }
    function tabHeaders(id) { const t = id === undefined ? tabId() : id; return t ? { 'X-Etoms-Tab': t } : {}; }
    function newTabId() {
        const b = new Uint8Array(16);
        (window.crypto || window.msCrypto).getRandomValues(b);
        return Array.from(b, function (x) { return x.toString(16).padStart(2, '0'); }).join('');
    }

    let accessToken = null;
    try { accessToken = store().getItem(TOKEN_KEY) || null; } catch { }
    let refreshing = null;                  // gộp nhiều lần refresh đồng thời thành 1

    // Mã tài khoản (claim "sub") trong token; '' nếu không đọc được.
    function tokenAccount(t) {
        try {
            const p = t.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
            return String(JSON.parse(atob(p + '==='.slice((p.length + 3) % 4))).sub || '');
        } catch { return ''; }
    }

    // 23/12 (lỗi buổi bảo vệ): hai tab cùng "Ghi nhớ đăng nhập" bằng hai tài khoản khác nhau dùng CHUNG một cookie, nên
    // lần đăng nhập sau đè lần trước. Tab đầu vẫn hiện "Xin chào, <BTC>" nhưng hết 15 phút token tự làm mới ra token của
    // tài khoản kia → bấm Tạo giải bị "Chỉ Ban tổ chức/Admin được tạo giải đấu". Nay: tab nhớ tài khoản nó đang hiển
    // thị; thấy tài khoản đổi thì dừng mọi thao tác (không gửi nhầm danh nghĩa) và báo rõ, mời tải lại trang.
    let pageAccount = accessToken ? tokenAccount(accessToken) : '';
    let switchedTo = null;                  // khác null = tài khoản của tab đã bị đổi ở tab khác
    function noteAccount(t) {
        const acc = t ? tokenAccount(t) : '';
        if (!acc) return true;
        if (!pageAccount) { pageAccount = acc; return true; }
        if (acc === pageAccount) return true;
        accountSwitched();
        return false;
    }
    function accountSwitched() {
        if (switchedTo) return;
        switchedTo = true;
        accessToken = null;                 // không gửi yêu cầu nào dưới danh nghĩa tài khoản khác
        try {
            const bar = document.createElement('div');
            bar.setAttribute('role', 'alert');
            bar.style.cssText = 'position:fixed;inset:0;z-index:5000;display:flex;align-items:center;justify-content:center;' +
                'background:rgba(8,10,20,.72);padding:16px';
            const box = document.createElement('div');
            box.style.cssText = 'max-width:520px;background:#fff;color:#1d2433;border-radius:14px;padding:24px 26px;' +
                'box-shadow:0 18px 50px rgba(0,0,0,.35);font:15px/1.55 system-ui,Segoe UI,sans-serif';
            const h = document.createElement('h3');
            h.textContent = 'Tài khoản của tab này vừa thay đổi';
            h.style.cssText = 'margin:0 0 10px;font-size:19px;font-weight:700';
            const p = document.createElement('p');
            p.textContent = 'Bạn vừa đăng nhập (hoặc đăng xuất) một tài khoản khác ở tab khác với "Ghi nhớ đăng nhập". ' +
                'Các tab ghi nhớ dùng chung một tài khoản nên tab này không còn đăng nhập tài khoản cũ. ' +
                'Muốn dùng nhiều tài khoản cùng lúc, hãy đăng nhập mỗi tab mà KHÔNG chọn "Ghi nhớ đăng nhập".';
            p.style.margin = '0 0 16px';
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'btn btn-primary'; b.textContent = 'Tải lại trang';
            b.onclick = function () { location.reload(); };
            box.append(h, p, b); bar.appendChild(box);
            (document.body || document.documentElement).appendChild(bar);
        } catch { }
    }
    // Tab "ghi nhớ" khác vừa đăng nhập / đăng xuất (localStorage đổi) → báo ngay, không đợi tới lần làm mới token.
    window.addEventListener('storage', function (e) {
        if (tabId() || e.storageArea !== localStorage || e.key !== TOKEN_KEY || !pageAccount || location.pathname === LOGIN_URL) return;
        if (!e.newValue) { accountSwitched(); return; }
        noteAccount(e.newValue);
    });

    function setAccessToken(t) {
        if (switchedTo) return;
        accessToken = t;
        try { const s = store(); if (t) s.setItem(TOKEN_KEY, t); else s.removeItem(TOKEN_KEY); } catch { }
    }
    function getAccessToken() { return accessToken; }

    function setUser(u) {
        try { const s = store(); if (u) s.setItem(USER_KEY, JSON.stringify(u)); else s.removeItem(USER_KEY); } catch { }
    }
    function getUser() {
        try { return JSON.parse(store().getItem(USER_KEY)); } catch { return null; }
    }

    // Trang Đăng nhập: mã tab gửi kèm yêu cầu đăng nhập (null = phiên ghi nhớ dùng chung). Tab đang có phiên riêng thì
    // dùng lại mã cũ để máy chủ thu hồi đúng phiên cũ của tab khi đăng nhập lại.
    function loginTabId(remember) { return remember ? null : (tabId() || newTabId()); }
    // Đăng nhập THÀNH CÔNG mới chuyển kiểu phiên của tab (thất bại thì tab giữ nguyên phiên cũ).
    function beginSession(id, token, user) {
        const oldTab = tabId();
        try {
            if (id) sessionStorage.setItem(TAB_KEY, id);
            else {
                sessionStorage.removeItem(TAB_KEY); sessionStorage.removeItem(TOKEN_KEY); sessionStorage.removeItem(USER_KEY);
                // Tab trước đó có phiên riêng mà nay đăng nhập ghi nhớ: thu hồi phiên riêng cũ của tab.
                if (oldTab) nativeFetch(API_BASE + '/auth/logout', { method: 'POST', credentials: 'include', headers: tabHeaders(oldTab) }).catch(function () { });
            }
        } catch { }
        switchedTo = null;
        pageAccount = token ? tokenAccount(token) : '';   // đăng nhập ngay tại tab này: tài khoản mới là của tab
        setAccessToken(token);
        setUser(user);
    }
    function switchedError() {
        return Object.assign(new Error('Tài khoản của tab này vừa thay đổi ở tab khác. Hãy tải lại trang.'),
            { status: 409, switched: true });
    }

    async function refresh() {
        // Refresh token dùng 1 lần (rotation), nên nhiều request cùng lúc phải dùng chung 1 lần refresh
        if (switchedTo) return Promise.reject(switchedError());
        if (!refreshing) {
            const before = accessToken;
            refreshing = (async () => {
                const res = await fetch(API_BASE + '/auth/refresh', {
                    method: 'POST', credentials: 'include', headers: tabHeaders()
                });
                const data = await res.json().catch(() => ({}));
                if (!res.ok) {
                    // Tab khác có thể vừa refresh xong (cookie chung đã xoay vòng) — dùng token nó để lại.
                    let shared = null;
                    try { shared = store().getItem(TOKEN_KEY); } catch { }
                    if (shared && shared !== before) {
                        if (!noteAccount(shared)) throw switchedError();
                        accessToken = shared; return accessToken;
                    }
                    throw Object.assign(new Error(data.message || 'Phiên đăng nhập hết hạn'),
                        { status: res.status, data });
                }
                if (!noteAccount(data.accessToken)) throw switchedError();
                setAccessToken(data.accessToken);
                return accessToken;
            })().finally(() => { refreshing = null; });
        }
        return refreshing;
    }

    function redirectToLogin(banData) {
        setAccessToken(null);
        if (banData) {
            try { sessionStorage.setItem('ban_info', JSON.stringify(banData)); } catch { }
        }
        const back = encodeURIComponent(location.pathname + location.search);
        location.href = `${LOGIN_URL}?returnUrl=${back}`;
    }

    // Dùng thay cho fetch ở mọi API cần đăng nhập
    async function apiFetch(path, options = {}) {
        const send = () => fetch(API_BASE + path, {
            ...options,
            credentials: 'include',
            headers: {
                ...(options.body && !(options.body instanceof FormData)
                    ? { 'Content-Type': 'application/json' } : {}),
                ...(options.headers || {}),
                ...(accessToken ? { Authorization: 'Bearer ' + accessToken } : {}),
            },
        });

        let res = await send();

        if (res.status === 401) {                    // token hết hạn -> refresh rồi thử lại 1 lần
            try { await refresh(); }
            catch (e) { if (!e.switched) redirectToLogin(e.data && e.data.code === 'ACCOUNT_BANNED' ? e.data : null); throw e; }
            res = await send();
        }
        if (res.status === 403) {
            const data = await res.clone().json().catch(() => ({}));
            if (data.code === 'ACCOUNT_BANNED') { redirectToLogin(data); throw new Error('ACCOUNT_BANNED'); }
        }
        return res;
    }

    // Gọi đầu mỗi trang cần đăng nhập. Tùy chọn: chỉ cho phép một số role.
    async function requireAuth(roles) {
        try { if (!accessToken) await refresh(); }
        catch (e) { redirectToLogin(e.data && e.data.code === 'ACCOUNT_BANNED' ? e.data : null); return null; }

        const res = await apiFetch('/api/me');
        if (!res.ok) { redirectToLogin(); return null; }
        const me = await res.json();
        setUser(me);

        if (roles && !roles.includes(me.role)) { location.href = '/'; return null; }
        return me;
    }

    // Kiểm tra nhẹ cho widget trên header: không chuyển hướng. Trả về user hoặc null.
    // Token đang nhớ (sessionStorage) có thể đã hết hạn từ lần trước — nếu /api/me báo 401 thì
    // refresh rồi thử lại đúng 1 lần, giống apiFetch, thay vì vội kết luận "chưa đăng nhập".
    // 22/12: máy chủ / cơ sở dữ liệu tạm mất (lỗi mạng hoặc 5xx) KHÔNG có nghĩa là chưa đăng nhập. Trước đây mọi lỗi
    // đều trả null nên trang bắt đăng nhập đẩy người dùng về trang Đăng nhập dù phiên vẫn còn. Nay ghi lại để
    // Ui.requireAuth báo mất kết nối và tự tải lại.
    let meUnavailable = false;
    function isUnavailable(status) { return !status || status >= 500; }
    async function tryGetMe() {
        meUnavailable = false;
        const callMe = () => nativeFetch(API_BASE + '/api/me', {
            credentials: 'include',
            headers: accessToken ? { Authorization: 'Bearer ' + accessToken } : {},
        });
        try {
            if (!accessToken) await refresh();
            let res = await callMe();
            if (res.status === 401) {
                await refresh();
                res = await callMe();
            }
            if (!res.ok) { meUnavailable = isUnavailable(res.status); return null; }
            const me = await res.json();
            setUser(me);
            return me;
        } catch (e) { meUnavailable = isUnavailable(e && e.status); return null; }
    }

    // Đăng xuất phiên của tab này: tab có phiên riêng chỉ đăng xuất tab đó (các tab/tài khoản khác giữ nguyên);
    // phiên ghi nhớ dùng chung thì đăng xuất mọi tab đang dùng chung.
    async function logout(to) {
        try { await nativeFetch(API_BASE + '/auth/logout', { method: 'POST', credentials: 'include', headers: tabHeaders() }); } catch { }
        setAccessToken(null);
        setUser(null);
        try { sessionStorage.removeItem(TAB_KEY); } catch { }
        location.href = to || LOGIN_URL;
    }


    window.Auth = {
        API_BASE, setAccessToken, getAccessToken, setUser, getUser,
        refresh, apiFetch, requireAuth, tryGetMe, logout, loginTabId, beginSession, isTabSession: function () { return !!tabId(); }, isSwitched: function () { return !!switchedTo; },
        serverUnavailable: function () { return meUnavailable; }
    };
})();
