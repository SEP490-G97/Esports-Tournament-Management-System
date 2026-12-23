// LUỒNG CHÍNH 1 — Trình tạo giải 6 bước (/tournament-setup/index.html). Giải tạo xong là BẢN NHÁP; xuất bản ở trang
// Quản lý giải (tournament-manage.js → POST api/tournaments/{id}/publish → TournamentPublishService).
//
// BẢNG TRA: nút trên màn hình → hàm trong file này → API → hàm ở máy chủ
// (controller: Controllers/TournamentSetupController.cs, service: Services/Impl/TournamentSetupService.cs)
// ┌──────────────────────────────────────┬──────────────────┬───────────────────────────────────────────┬──────────────────────────────────┐
// │ Nút / thao tác                       │ Hàm JS           │ API                                       │ Hàm C# (service)                 │
// ├──────────────────────────────────────┼──────────────────┼───────────────────────────────────────────┼──────────────────────────────────┤
// │ Mở trang có ?id= (F5, làm tiếp)      │ resumeDraft      │ GET  api/TournamentSetup/{id}             │ GetDraftAsync                    │
// │ B1 "Lưu & sang bước 2" (lần đầu)     │ saveStep1        │ POST api/TournamentSetup/step1            │ CreateStep1GeneralInfoAsync      │
// │ B1 "Lưu & sang bước 2" (đã có nháp)  │ saveStep1        │ PUT  api/TournamentSetup/{id}/step1       │ UpdateStep1GeneralInfoAsync      │
// │ B1 ảnh bìa (chọn ảnh / dán link)     │ BannerPicker     │ POST api/TournamentSetup/{id}/banner      │ SetBannerAsync                   │
// │ B2 "Lưu & sang bước 3"               │ saveStep2        │ PUT  api/TournamentSetup/{id}/step2-timeline │ UpdateStep2TimelineAsync      │
// │ Vào bước 3 (nạp các vòng)            │ loadStep3        │ GET  api/TournamentSetup/{id}/step3-bo-config │ GetStep3BoConfigAsync        │
// │ B3 "Lưu số ván & sang bước 4"        │ saveStep3        │ PUT  api/TournamentSetup/{id}/step3-bo-config │ UpdateStep3BoConfigAsync     │
// │ B4 "Lưu tài chính & sang bước 5"     │ saveStep4        │ PUT  api/TournamentSetup/{id}/step4-finance   │ UpdateStep4FinanceAsync      │
// │ B5 "Lưu & sang bước 6"               │ saveStep5        │ (js/rules-editor.js tự gọi API thể lệ)    │ TournamentRulebookService        │
// │ B6 "Lưu bản nháp"                    │ saveStep6        │ PUT  api/TournamentSetup/{id}/step6-requirements │ SaveStep6RequirementsAsync │
// │ "← Quay lại" / bấm thanh bước        │ goToStep         │ (không gọi API)                           │                                  │
// └──────────────────────────────────────┴──────────────────┴───────────────────────────────────────────┴──────────────────────────────────┘
// Luật tên giải: duy nhất trong một tựa game (Utils/TournamentNameRule.cs) — trùng thì máy chủ trả 409, hiện dưới ô Tên.
//
// Bố cục file: 1. trạng thái + hàm phụ · 2. nạp danh mục · 3. lưu từng bước · 4. chuyển bước · 5. mở lại bản nháp · 6. khởi động

// ===================== 1. Trạng thái + hàm phụ =====================

var currentTournamentId = null;   // mã bản nháp; có sau khi lưu bước 1 (hoặc mở trang với ?id=)
var savedGameId = null;           // tựa game đã lưu — đổi game thì bước 5 phải nạp lại bộ luật của game mới
var banner = null;                // BannerPicker của bước 1
var rulesEditor = null;           // khối thể lệ bước 5 (js/rules-editor.js), dựng khi lần đầu vào bước 5
var timeline = null;              // Ui.liveTimeline của bước 2
var step3Rounds = [];             // các vòng knockout đang hiện ở bước 3
var BO_CHOICES = [1, 3, 5, 7];
var HOUR = 3600 * 1000;

function el(id) { return document.getElementById(id); }
function flashBox() { return el('flash'); }

function showError(message) {
    Ui.showAlert(flashBox(), 'danger', message);
    window.scrollTo({ top: 0, behavior: 'smooth' });
}

// Số nguyên trong khoảng [min, max]; trả về null nếu sai.
function readInt(id, min, max) {
    var raw = (el(id).value || '').trim();
    if (!/^\d+$/.test(raw)) return null;
    var n = parseInt(raw, 10);
    return n >= min && n <= max ? n : null;
}

// Giá trị ô datetime-local -> Date, hoặc null nếu bỏ trống/sai.
function readDate(id) {
    var raw = el(id).value;
    if (!raw) return null;
    var d = new Date(raw);
    return isNaN(d.getTime()) ? null : d;
}

// Khóa nút trong lúc gửi (bấm đúp không gửi hai lần), mở lại khi xong hoặc lỗi.
async function withButton(btn, work) {
    if (!btn || btn.disabled) return;
    btn.disabled = true;
    try { await work(); } finally { btn.disabled = false; }
}

// Vòng bảng rồi loại trực tiếp: số đội tối đa nhỏ nhất hợp lệ (mỗi bảng ≥ 2 đội, vào knockout ≤ một nửa) — cùng luật
// với máy chủ (TournamentSetupService.MinHybridTeams).
function minHybridTeams(groups, advance) {
    var need = Math.max(4, groups * 2, groups * advance * 2), p = 1;
    while (p < need) p *= 2;
    return p;
}

// Ẩn/hiện khối vòng bảng (TOUR-04) theo thể thức; tranh hạng Ba chỉ có ở loại trực tiếp và vòng bảng rồi loại trực tiếp.
function syncFormat() {
    var format = el('tFormat').value, third = el('chkThirdPlace');
    el('hybridConfigBlock').style.display = format === 'HYBRID' ? 'block' : 'none';
    third.disabled = !(format === 'SINGLE_ELIMINATION' || format === 'HYBRID');
    if (third.disabled) third.checked = false;
}

// Có lệ phí -> hiện dấu * bắt buộc ở khối tài khoản.
function syncFeeRequired() {
    document.querySelector('[data-fee-req]').hidden = !(Number(el('tEntryFee').value) > 0);
}

// Có mã bản nháp thì ghi lên địa chỉ trang (?id=) để F5 / quay lại sau mở đúng bản nháp này.
function rememberDraftInUrl(id) {
    if (Ui.qsInt('id') !== id) history.replaceState(null, '', location.pathname + '?id=' + id);
}

// ===================== 2. Nạp danh mục =====================

// Danh sách tựa game kèm luật đội hình để BTC biết mỗi đội cần bao nhiêu người.
async function loadGameSelect() {
    var gameSelect = el('tGameId');
    try {
        var res = await Api.get('/api/teams/games');
        var games = Array.isArray(res) ? res : (res && res.data ? res.data : []);
        gameSelect.innerHTML = games.length > 0
            ? '<option value="">-- Chọn tựa game --</option>' + games.map(function (g) {
                var rule = g.maxStarters ? ' · ' + g.maxStarters + ' chính thức' + (g.maxSubstitutes ? ', dự bị không bắt buộc (tối đa ' + g.maxSubstitutes + ')' : '') : '';
                return '<option value="' + g.gameId + '">' + Ui.escapeHtml(g.title + rule) + '</option>';
            }).join('')
            : '<option value="">-- Chưa có tựa game khả dụng --</option>';
    } catch (e) {
        gameSelect.innerHTML = '<option value="">-- Không thể tải danh sách game --</option>';
    }
}

// Ban tổ chức là một tổ chức: giải luôn đứng tên một đơn vị đã duyệt mà bạn là Chủ nhiệm / Điều hành giải.
async function loadOrganizerUnit() {
    var select = el('tOrganizerUnit');
    var submit = document.querySelector('#step1Form button[type="submit"]');
    var hint = el('tOrganizerUnitHint');
    try {
        var who = await Api.get('/api/TournamentSetup/organizer-identity');
        var orgs = (who && who.organizations) || [];
        if (!orgs.length) {
            select.innerHTML = '<option value="">Chưa thuộc đơn vị nào</option>';
            select.disabled = true;
            if (submit) submit.disabled = true;
            hint.innerHTML = 'Bạn cần thuộc một đơn vị tổ chức đã được duyệt (Chủ nhiệm hoặc Điều hành giải) mới tạo được giải. ' +
                '<a href="/organization/index.html?mine=1">Lập đơn vị hoặc xem lời mời</a>.';
            return;
        }
        select.innerHTML = orgs.map(function (o) { return '<option value="' + Number(o.organizationId) + '">' + Ui.escapeHtml(o.name) + '</option>'; }).join('');
        select.disabled = orgs.length === 1;   // chỉ một đơn vị thì khóa cho rõ là không đổi được
        hint.textContent = 'Giải đứng tên đơn vị tổ chức bạn đang là Chủ nhiệm hoặc Điều hành giải.';
    } catch (e) {
        select.innerHTML = '<option value="">Không tải được đơn vị</option>';
        select.disabled = true;
        if (submit) submit.disabled = true;
    }
}

// ===================== 3. Lưu từng bước =====================

// Bước 1 — thông tin chung + thể thức (TOUR-01, TOUR-03, TOUR-04).
async function saveStep1() {
    var form = el('step1Form');
    Ui.clearFieldErrors(form);
    Ui.clearAlert(flashBox());

    var name = el('tName').value.trim().replace(/\s+/g, ' ');
    var gameId = parseInt(el('tGameId').value, 10);
    var format = el('tFormat').value;
    if (name.length < 3 || name.length > 200) {
        Ui.applyFieldErrors(form, { Name: 'Tên giải đấu phải từ 3 đến 200 ký tự (hiện có ' + name.length + ' ký tự).' });
        el('tName').focus();
        return showError('Tên giải đấu phải từ 3 đến 200 ký tự.');
    }
    if (!gameId) return showError('Vui lòng chọn tựa game thi đấu.');

    var groupCount = null, advancing = null;
    if (format === 'HYBRID') {
        groupCount = readInt('tGroupCount', 2, 16);
        advancing = readInt('tAdvancingPerGroup', 1, 8);
        if (groupCount === null || (groupCount & (groupCount - 1)) !== 0) return showError('Số bảng đấu phải là lũy thừa của 2: 2, 4, 8 hoặc 16.');
        if (advancing === null) return showError('Số đội đi tiếp mỗi bảng phải là số nguyên từ 1 đến 8.');
        if (minHybridTeams(groupCount, advancing) > 128)
            return showError(groupCount + ' bảng × ' + advancing + ' đội đi tiếp = ' + groupCount * advancing + ' đội vào knockout, cần ít nhất ' +
                groupCount * advancing * 2 + ' đội tham dự — vượt mức tối đa 128 đội. Hãy giảm số bảng hoặc số đội đi tiếp mỗi bảng.');
    }

    var payload = {
        name: name,
        description: el('tDesc').value,
        gameId: gameId,
        organizationId: parseInt(el('tOrganizerUnit').value, 10) || null,
        location: '',
        format: format,
        hasThirdPlaceMatch: el('chkThirdPlace').checked,
        groupCount: groupCount,
        advancingPerGroup: advancing
    };

    try {
        var created = !currentTournamentId;
        if (created) {
            var res = await Api.post('/api/TournamentSetup/step1', payload);
            currentTournamentId = res.tournamentId || res;
            rememberDraftInUrl(currentTournamentId);
            await banner.flush();   // ảnh chọn trước khi có mã giải: tải lên bây giờ
        } else {
            // Đã có bản nháp (quay lại bước 1) -> SỬA bản nháp đó, không tạo thêm giải.
            await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step1', payload);
        }
        // Đổi tựa game: máy chủ đã gỡ bộ luật của game cũ -> bước 5 dựng lại theo game mới.
        if (savedGameId !== null && savedGameId !== gameId) resetStep5();
        savedGameId = gameId;
        // Số đội tối đa ở bước 2 không còn đủ cho cấu hình bảng mới thì nâng lên mức nhỏ nhất hợp lệ (máy chủ làm y như vậy).
        if (format === 'HYBRID' && (parseInt(el('tMaxTeams').value, 10) || 0) < minHybridTeams(groupCount, advancing))
            el('tMaxTeams').value = String(minHybridTeams(groupCount, advancing));
        el('lblTournamentId').textContent = name;
        markSaved(1); switchStep(2);
        Ui.showAlert(flashBox(), 'success', created
            ? 'Đã khởi tạo bản nháp giải đấu. Tiếp tục cài đặt thời gian và số đội.'
            : 'Đã cập nhật thông tin giải. Kiểm tra lại thời gian và số đội.');
    } catch (err) {
        // 409 = tên giải trùng giải khác cùng tựa game (TournamentNameRule): hiện ngay dưới ô Tên.
        Ui.applyFieldErrors(form, err.status === 409 ? { Name: err.message } : err.fieldErrors);
        if (err.status === 409) el('tName').focus();
        showError(err.message);
    }
}

// Bước 2 — thời gian + số đội (TOUR-02). Luật 4 mốc giống máy chủ (Utils/TournamentTimeline.cs); lỗi hiện ngay dưới ô.
function timelineRules(v) {
    var e = {}, now = Date.now();
    var open = v.tRegOpen, close = v.tRegClose, start = v.tStart, end = v.tEnd;
    // Mở đăng ký cho lệch 5 phút: chọn giờ xong mới bấm lưu.
    if (open && open.getTime() < now - 5 * 60 * 1000) e.tRegOpen = 'Không chọn thời gian đã qua — mở đăng ký phải từ bây giờ trở đi.';
    if (close && close.getTime() <= now) e.tRegClose = 'Không chọn thời gian đã qua.';
    else if (open && close && close <= open) e.tRegClose = 'Đóng đăng ký phải sau mở đăng ký.';
    else if (open && close && close - open < 24 * HOUR) e.tRegClose = 'Thời gian nhận đăng ký phải kéo dài ít nhất 1 ngày (từ 24 giờ).';
    if (start && start.getTime() <= now) e.tStart = 'Không chọn thời gian đã qua.';
    else if (close && start && start - close < HOUR) e.tStart = 'Khai mạc phải sau đóng đăng ký ít nhất 1 giờ để Ban tổ chức duyệt đơn và sinh nhánh đấu.';
    if (end && end.getTime() <= now) e.tEnd = 'Không chọn thời gian đã qua.';
    else if (start && end && end - start < HOUR) e.tEnd = 'Kết thúc phải sau khai mạc ít nhất 1 giờ.';
    ['tRegOpen', 'tRegClose', 'tStart', 'tEnd'].forEach(function (id) { if (!v[id] && !e[id]) e[id] = 'Chọn ngày giờ.'; });
    return e;
}

async function saveStep2() {
    Ui.clearAlert(flashBox());
    if (!currentTournamentId) return showError('Chưa có mã giải đấu — hãy hoàn thành bước 1 trước.');
    if (!timeline.check()) return showError('Mốc thời gian chưa hợp lệ — xem thông báo đỏ dưới từng ô.');
    var open = readDate('tRegOpen'), close = readDate('tRegClose'), start = readDate('tStart'), end = readDate('tEnd');

    var maxTeams = readInt('tMaxTeams', 4, 128);
    if (maxTeams === null || (maxTeams & (maxTeams - 1)) !== 0)
        return showError('Số đội tối đa phải là lũy thừa của 2, từ 4 đến 128 (4, 8, 16, 32, 64, 128).');
    // Bảng đấu + knockout: cùng luật với máy chủ (UpdateStep2TimelineAsync) — báo trước, chỉ rõ cách sửa.
    if (el('tFormat').value === 'HYBRID') {
        var groups = parseInt(el('tGroupCount').value, 10);
        var adv = parseInt(el('tAdvancingPerGroup').value, 10);
        if (groups && maxTeams < groups * 2)
            return showError('Với ' + groups + ' bảng, mỗi bảng cần ít nhất 2 đội — số đội tối đa phải từ ' + groups * 2 + ' trở lên.');
        if (groups && adv && groups * adv > maxTeams / 2)
            return showError(groups + ' bảng × ' + adv + ' đội đi tiếp = ' + groups * adv + ' đội vào knockout, quá nhiều so với ' + maxTeams +
                ' đội tham dự (tối đa một nửa, tức ' + maxTeams / 2 + ' đội). Tăng số đội tối đa, hoặc quay lại bước 1 giảm số bảng / số đội đi tiếp mỗi bảng.');
    }

    try {
        await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step2-timeline', {
            registrationOpenDate: open.toISOString(),
            registrationCloseDate: close.toISOString(),
            tournamentStartDate: start.toISOString(),
            tournamentEndDate: end.toISOString(),
            maxTeams: maxTeams
        });
        markSaved(2); switchStep(3);
    } catch (err) {
        showError(err.message);
    }
}

// Bước 3 — số ván (Best of) cho từng vòng knockout thật của giải (theo thể thức + số đội đã lưu) (TOUR-05).
async function loadStep3() {
    var box = el('boRounds');
    if (!currentTournamentId) return;
    box.innerHTML = '<div class="hint">Đang tải các vòng…</div>';
    step3Rounds = [];
    try {
        var board = await Api.get('/api/TournamentSetup/' + currentTournamentId + '/step3-bo-config');
        step3Rounds = Array.isArray(board.rounds) ? board.rounds : [];
        var note = board.note ? '<div class="hint mb-2">' + Ui.escapeHtml(board.note) + '</div>' : '';
        if (!step3Rounds.length) { box.innerHTML = note || '<div class="hint">Giải không có vòng loại trực tiếp.</div>'; return; }
        box.innerHTML = note + '<div class="form-grid">' + step3Rounds.map(function (r) {
            var id = 'bo-round-' + Number(r.roundNo);
            return '<div class="field"><label for="' + id + '">' + Ui.escapeHtml(r.label) + ' <span class="req">*</span></label>' +
                '<select class="select" id="' + id + '" data-round="' + Number(r.roundNo) + '" required>' +
                BO_CHOICES.map(function (bo) {
                    return '<option value="' + bo + '"' + (bo === r.bestOf ? ' selected' : '') + '>BO' + bo + ' — thắng ' + ((bo + 1) / 2) + ' ván</option>';
                }).join('') + '</select></div>';
        }).join('') + '</div>' +
        (board.knockoutTeams ? '<div class="hint">Nhánh loại trực tiếp có ' + Number(board.knockoutTeams) + ' suất.</div>' : '');
    } catch (err) {
        box.innerHTML = '<div class="hint">Không tải được danh sách vòng.</div>';
        showError(err.message);
    }
}

async function saveStep3() {
    if (!currentTournamentId) return;
    var configs = [], invalid = false;
    document.querySelectorAll('#boRounds select[data-round]').forEach(function (sel) {
        var bo = parseInt(sel.value, 10), round = parseInt(sel.dataset.round, 10);
        var ok = BO_CHOICES.indexOf(bo) >= 0 && round >= 1;
        sel.classList.toggle('is-invalid', !ok);
        if (!ok) invalid = true;
        configs.push({ stageOrder: round, roundNo: round, roundName: '', bestOf: bo });
    });
    if (invalid) return showError('Best of chỉ được là 1, 3, 5 hoặc 7.');
    if (step3Rounds.length && configs.length !== step3Rounds.length) return showError('Hãy chọn Best of cho đủ tất cả các vòng.');
    try {
        await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step3-bo-config', { roundConfigs: configs });
        markSaved(3); switchStep(4);
    } catch (err) {
        showError(err.message);
    }
}

// Bước 4 — lệ phí, tài khoản nhận phí, giải thưởng (TOUR-06). LI-02: chỉ lưu thông tin, không thanh toán.
async function saveStep4() {
    var form = el('step4Form'), holder = el('tAccountName');
    Ui.clearAlert(flashBox());
    Ui.clearFieldErrors(form);
    if (!currentTournamentId) return;

    var feeRaw = (el('tEntryFee').value || '0').trim();
    if (!/^\d+$/.test(feeRaw) || Number(feeRaw) > 100000000)
        return showError('Lệ phí tham gia phải là số nguyên từ 0 đến 100.000.000 VNĐ.');
    var fee = Number(feeRaw);
    holder.value = BankAccount.normalizeHolder(holder.value);
    var bad = BankAccount.validate(fee, el('tBankName').value, el('tAccountNumber').value, holder.value);
    if (bad) {
        var errs = {}; errs[bad.field] = bad.message;
        Ui.applyFieldErrors(form, errs);
        return showError(bad.message);
    }

    try {
        await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step4-finance', {
            entryFee: fee,
            bankName: el('tBankName').value,
            accountNumber: el('tAccountNumber').value.trim(),
            accountName: holder.value,
            prizePoolDescription: el('tPrize').value
        });
        markSaved(4); switchStep(5);
    } catch (err) {
        showError(err.message);
    }
}

// Bước 5 — thể lệ & bộ luật (soạn trên web / tải PDF / chọn bộ luật). Bỏ qua được, sửa sau ở trang Sửa thông tin.
async function loadStep5() {
    if (rulesEditor || !currentTournamentId) return;
    try { rulesEditor = await RulesEditor.mount(el('rulesRoot'), currentTournamentId); }
    catch (e) { el('rulesRoot').innerHTML = '<div class="hint">Không tải được phần thể lệ — có thể bỏ qua và bổ sung sau.</div>'; }
}

// Đổi tựa game ở bước 1: khối thể lệ đang dựng theo game cũ -> bỏ đi, lần sau vào bước 5 dựng lại.
function resetStep5() {
    rulesEditor = null;
    el('rulesRoot').innerHTML = '<div class="hint">Đang tải…</div>';
}

async function saveStep5() {
    if (!currentTournamentId || !rulesEditor) { markSaved(5); return switchStep(6); }
    try {
        var r = await rulesEditor.save();
        if (r.messages.length) Ui.showAlert(flashBox(), 'success', r.messages.join(' '));
        markSaved(5); switchStep(6);
    } catch (err) {
        showError(err.message || 'Không lưu được thể lệ.');
    }
}

// Bước 6 — yêu cầu hồ sơ, lưu bản nháp (TOUR-07). Góp ý 25/11: KHÔNG công bố ngay — giải ở trạng thái Bản nháp; người tạo
// xem lại rồi bấm "Xuất bản giải" (có hộp xác nhận) ở trang Quản lý giải.
async function saveStep6() {
    if (!currentTournamentId) return;
    try {
        await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step6-requirements', {
            requireStudentCard: el('chkStudentCard').checked,
            requirePaymentBill: el('chkPaymentProof').checked,
            requireIgnVerify: el('chkIgn').checked
        });
        Ui.setFlash('Đã lưu giải ở trạng thái Bản nháp — giải chưa hiện với mọi người. Kiểm tra các điều kiện bên dưới, sửa thông tin nếu cần, rồi bấm "Xuất bản giải" để công bố.', 'success');
        location.href = '/tournament/manage.html?id=' + currentTournamentId;
    } catch (err) {
        showError(err.message);
    }
}

// ===================== 4. Chuyển bước =====================
// Thanh bước bấm được: về bất kỳ bước đã qua, hoặc tiến tới bước đã từng tới (maxReached).
// Sửa bước 1–2 (game, thể thức, số đội) làm đổi các vòng đấu nên phải đi lại từ bước kế tiếp.

var currentStep = 1, maxReached = 1, dirtySteps = {};

function markSaved(step) {
    var changed = dirtySteps[step] !== false;   // lần lưu đầu, hoặc có sửa từ lần lưu trước
    dirtySteps[step] = false;
    maxReached = step <= 2 && changed ? step + 1 : Math.max(maxReached, step + 1);
}

function goToStep(n) {
    if (!n || n === currentStep || n > maxReached) return;
    if (n > currentStep && dirtySteps[currentStep])
        return showError('Bước ' + currentStep + ' có thay đổi chưa lưu — bấm nút "Lưu" ở cuối bước trước khi sang bước sau.');
    Ui.clearAlert(flashBox());
    switchStep(n);
}

function wireStepTabs() {
    document.querySelectorAll('.wizard-steps [data-step]').forEach(function (tab) {
        var n = parseInt(tab.dataset.step, 10);
        tab.addEventListener('click', function () { goToStep(n); });
        tab.addEventListener('keydown', function (e) {
            if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); goToStep(n); }
        });
    });
    // Gõ/chọn gì trong một bước thì bước đó "chưa lưu" cho tới khi bấm Lưu.
    for (var i = 1; i <= 6; i++) (function (step) {
        var panel = el('panelStep' + step);
        if (!panel) return;
        ['input', 'change'].forEach(function (ev) { panel.addEventListener(ev, function () { dirtySteps[step] = true; }); });
    })(i);
    // Nút "← Quay lại" ở mỗi bước: về bước trước, giữ nguyên dữ liệu đã nhập (lưu lại sẽ cập nhật bản nháp).
    document.querySelectorAll('[data-back]').forEach(function (b) {
        b.addEventListener('click', function () { Ui.clearAlert(flashBox()); switchStep(parseInt(b.dataset.back, 10)); });
    });
}

function switchStep(stepNum) {
    currentStep = stepNum;
    if (stepNum > maxReached) maxReached = stepNum;
    // Bước 6: ô "Yêu cầu biên lai" cố định theo lệ phí ở bước 4 (19/12) — có lệ phí thì luôn tích, miễn phí thì không.
    if (stepNum === 6) {
        var free = !(Number(el('tEntryFee').value) > 0), bill = el('chkPaymentProof');
        bill.disabled = true;
        bill.checked = !free;
        bill.title = free ? 'Giải miễn phí nên không cần biên lai' : 'Giải có lệ phí nên bắt buộc nộp biên lai';
    }
    for (var i = 1; i <= 6; i++) {
        var panel = el('panelStep' + i), tab = el('tabStep' + i);
        if (panel) panel.style.display = (i === stepNum) ? 'block' : 'none';
        if (!tab) continue;
        // Giao diện bước nằm trong site.css: .step-tab.active / .done / .reachable
        var reachable = i <= maxReached && i !== stepNum;
        tab.classList.toggle('active', i === stepNum);
        tab.classList.toggle('done', i < stepNum || (reachable && i < maxReached));
        tab.classList.toggle('reachable', reachable);
        if (reachable) { tab.setAttribute('role', 'button'); tab.tabIndex = 0; tab.title = 'Về bước ' + i; }
        else { tab.removeAttribute('role'); tab.removeAttribute('tabindex'); tab.removeAttribute('title'); }
        if (i === stepNum) tab.setAttribute('aria-current', 'step'); else tab.removeAttribute('aria-current');
    }
    window.scrollTo({ top: 0, behavior: 'smooth' });
    if (stepNum === 3) loadStep3();
    if (stepNum === 5) loadStep5();
}

// ===================== 5. Mở lại bản nháp (?id=) =====================
// F5 giữa chừng hoặc quay lại làm tiếp: nạp đủ 6 bước từ máy chủ, mọi bước đều bấm tới được.

async function resumeDraft(id) {
    var d;
    try {
        d = await Api.get('/api/TournamentSetup/' + id);
    } catch (err) {
        if (err.status === 409) {   // đã công bố: sửa ở trang Sửa thông tin
            Ui.setFlash(err.message, 'danger');
            location.replace('/tournament/manage.html?id=' + id);
            return;
        }
        history.replaceState(null, '', location.pathname);   // mã sai / không phải giải của mình: bắt đầu giải mới
        showError(err.message);
        return;
    }
    currentTournamentId = d.tournamentId;
    savedGameId = d.gameId;
    // Bước 1
    el('tName').value = d.name;
    el('tDesc').value = d.description || '';
    el('tGameId').value = String(d.gameId);
    if (d.organizationId) el('tOrganizerUnit').value = String(d.organizationId);
    el('tFormat').value = d.format;
    if (d.groupCount) el('tGroupCount').value = String(d.groupCount);
    if (d.advancePerGroup) el('tAdvancingPerGroup').value = String(d.advancePerGroup);
    syncFormat();
    el('chkThirdPlace').checked = !!d.hasThirdPlaceMatch && !el('chkThirdPlace').disabled;
    banner.show(d.bannerUrl);
    el('lblTournamentId').textContent = d.name;
    // Bước 2 (máy chủ trả giờ UTC không kèm Z)
    el('tRegOpen').value = Ui.localInputValue(Ui.parseUtc(d.regOpenAt));
    el('tRegClose').value = Ui.localInputValue(Ui.parseUtc(d.regCloseAt));
    el('tStart').value = Ui.localInputValue(Ui.parseUtc(d.startAt));
    if (d.endAt) el('tEnd').value = Ui.localInputValue(Ui.parseUtc(d.endAt));
    el('tMaxTeams').value = String(d.maxTeams);
    // Bước 4
    el('tEntryFee').value = String(Math.round(d.entryFee || 0));
    var bank = BankAccount.parse(d.bankAccountInfo);
    await BankAccount.fillSelect(el('tBankName'), bank && bank.bank);
    el('tAccountNumber').value = bank ? bank.number : '';
    el('tAccountName').value = bank ? bank.holder : '';
    el('tPrize').value = d.prizeStructure || '';
    syncFeeRequired();
    // Bước 6
    el('chkStudentCard').checked = !!d.requireIdentityDocument;
    el('chkIgn').checked = !!d.requireInGameName;

    for (var i = 1; i <= 6; i++) dirtySteps[i] = false;
    maxReached = 6;
    switchStep(1);
    Ui.showAlert(flashBox(), 'success', 'Đang làm tiếp bản nháp "' + d.name + '". Sửa bước nào thì bấm Lưu ở bước đó.');
}

// ===================== 6. Khởi động =====================

document.addEventListener('DOMContentLoaded', async function () {
    var user = await Ui.requireAuth(['ORGANIZER']);
    if (!user) return;

    Ui.consumeFlash(flashBox());
    wireStepTabs();
    await Promise.all([loadGameSelect(), loadOrganizerUnit()]);

    el('tFormat').addEventListener('change', syncFormat);
    syncFormat();

    // Ảnh bìa (mục 22): chọn ngay ở bước 1, tải lên khi bước 1 lưu xong (lúc đó mới có mã giải).
    banner = BannerPicker.mount(el('bannerRoot'), { tournamentId: function () { return currentTournamentId; }, current: null });
    timeline = Ui.liveTimeline(['tRegOpen', 'tRegClose', 'tStart', 'tEnd'], timelineRules);
    BankAccount.fillSelect(el('tBankName'));
    BankAccount.wireInputs(el('tAccountNumber'), el('tAccountName'));
    el('tEntryFee').addEventListener('input', syncFeeRequired);
    syncFeeRequired();

    // Mỗi nút Lưu khóa lại trong lúc gửi (bấm đúp không tạo hai giải / gửi hai lần).
    function onSubmit(formId, save) {
        el(formId).addEventListener('submit', function (e) {
            e.preventDefault();
            withButton(e.target.querySelector('button[type="submit"]'), save);
        });
    }
    onSubmit('step1Form', saveStep1);
    onSubmit('step2Form', saveStep2);
    onSubmit('step4Form', saveStep4);
    onSubmit('step5Form', saveStep6);   // form của bước 6 mang id step5Form (tên cũ trong HTML)
    el('saveStep3').addEventListener('click', function () { withButton(this, saveStep3); });
    el('saveStep5').addEventListener('click', function () { withButton(this, saveStep5); });
    el('skipStep5').addEventListener('click', function () { markSaved(5); switchStep(6); });

    var resumeId = Ui.qsInt('id');
    if (resumeId) await resumeDraft(resumeId);
});
