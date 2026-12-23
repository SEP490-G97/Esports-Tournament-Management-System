var currentTournamentId = null;

function flashBox() { return document.getElementById('flash'); }

function showError(message) {
    Ui.showAlert(flashBox(), 'danger', message);
    window.scrollTo({ top: 0, behavior: 'smooth' });
}

// Số nguyên trong khoảng [min, max]; trả về null nếu sai.
function readInt(id, min, max) {
    var raw = (document.getElementById(id).value || '').trim();
    if (!/^\d+$/.test(raw)) return null;
    var n = parseInt(raw, 10);
    return n >= min && n <= max ? n : null;
}

// Giá trị ô datetime-local -> ISO, hoặc null nếu bỏ trống/sai.
function readDate(id) {
    var raw = document.getElementById(id).value;
    if (!raw) return null;
    var d = new Date(raw);
    return isNaN(d.getTime()) ? null : d;
}

// Nạp danh sách Tựa Game trực tiếp từ DB vào Dropdown Select
async function loadGameSelect() {
    var gameSelect = document.getElementById('tGameId');
    if (!gameSelect) return;
    try {
        var res = await Api.get('/api/teams/games');
        var games = Array.isArray(res) ? res : (res && res.data ? res.data : []);
        gameSelect.innerHTML = games.length > 0
            ? '<option value="">-- Chọn tựa game --</option>' + games.map(function (g) {
                // Kèm luật đội hình của game để BTC biết mỗi đội cần bao nhiêu người.
                var rule = g.maxStarters ? ' · ' + g.maxStarters + ' chính thức' + (g.maxSubstitutes ? ', dự bị không bắt buộc (tối đa ' + g.maxSubstitutes + ')' : '') : '';
                return '<option value="' + g.gameId + '">' + Ui.escapeHtml(g.title + rule) + '</option>';
            }).join('')
            : '<option value="">-- Chưa có tựa game khả dụng --</option>';
    } catch (e) {
        gameSelect.innerHTML = '<option value="">-- Không thể tải danh sách game --</option>';
    }
}

// Đơn vị tổ chức gắn với tài khoản: tên tài khoản (mặc định) hoặc đơn vị tổ chức đã duyệt mà tài khoản phụ trách.
async function loadOrganizerUnit() {
    var select = document.getElementById('tOrganizerUnit');
    if (!select) return;
    // Ban tổ chức là một tổ chức: giải luôn đứng tên một đơn vị đã duyệt mà bạn là Chủ nhiệm / Điều hành giải.
    var submit = document.querySelector('#step1Form button[type="submit"]');
    var hint = document.getElementById('tOrganizerUnitHint');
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

document.addEventListener('DOMContentLoaded', async function () {
    var user = await Ui.requireAuth(['ORGANIZER']);
    if (!user) return;

    Ui.consumeFlash(flashBox());
    wireStepTabs();
    await Promise.all([loadGameSelect(), loadOrganizerUnit()]);

    // Ẩn/hiện khối cấu hình Hybrid (TOUR-04) khi chọn Thể thức; vòng tròn không có trận tranh hạng Ba.
    var formatSelect = document.getElementById('tFormat');
    var hybridBlock = document.getElementById('hybridConfigBlock');
    var thirdPlace = document.getElementById('chkThirdPlace');
    function syncFormat() {
        hybridBlock.style.display = formatSelect.value === 'HYBRID' ? 'block' : 'none';
        // Tranh hạng Ba chỉ có ở loại trực tiếp / vòng bảng rồi loại trực tiếp (loại kép đã có nhánh thua).
        thirdPlace.disabled = !(formatSelect.value === 'SINGLE_ELIMINATION' || formatSelect.value === 'HYBRID');
        if (thirdPlace.disabled) thirdPlace.checked = false;
    }
    formatSelect.addEventListener('change', syncFormat);
    syncFormat();

    // Ảnh bìa (mục 22): chọn ngay ở bước 1, tải lên khi bước 1 lưu xong (lúc đó mới có mã giải).
    var banner = BannerPicker.mount(document.getElementById('bannerRoot'), {
        tournamentId: function () { return currentTournamentId; },
        current: null
    });

    // TOUR-01, TOUR-03, TOUR-04: Bước 1 - Thông tin & Thể thức
    var step1Form = document.getElementById('step1Form');
    var step1Saving = false;
    step1Form.addEventListener('submit', async function (e) {
        e.preventDefault();
        Ui.clearFieldErrors(step1Form);
        Ui.clearAlert(flashBox());

        var name = document.getElementById('tName').value.trim();
        var gameId = parseInt(document.getElementById('tGameId').value, 10);
        var selectedFormat = formatSelect.value;
        if (name.length < 3 || name.length > 200) {
            // Lỗi hiện ngay dưới ô (trước đây trình duyệt tự chặn bằng minlength, không hiện câu báo nào — góp ý 08/12).
            Ui.applyFieldErrors(step1Form, { Name: 'Tên giải đấu phải từ 3 đến 200 ký tự (hiện có ' + name.length + ' ký tự).' });
            document.getElementById('tName').focus();
            return showError('Tên giải đấu phải từ 3 đến 200 ký tự.');
        }
        if (!gameId) return showError('Vui lòng chọn tựa game thi đấu.');

        var groupCount = null, advancing = null;
        if (selectedFormat === 'HYBRID') {
            groupCount = readInt('tGroupCount', 2, 16);
            advancing = readInt('tAdvancingPerGroup', 1, 8);
            if (groupCount === null || (groupCount & (groupCount - 1)) !== 0) return showError('Số bảng đấu phải là lũy thừa của 2: 2, 4, 8 hoặc 16.');
            if (advancing === null) return showError('Số đội đi tiếp mỗi bảng phải là số nguyên từ 1 đến 8.');
            if (minHybridTeams(groupCount, advancing) > 128)
                return showError(groupCount + ' bảng × ' + advancing + ' đội đi tiếp = ' + groupCount * advancing + ' đội vào knockout, cần ít nhất ' +
                    groupCount * advancing * 2 + ' đội tham dự — vượt mức tối đa 128 đội. Hãy giảm số bảng hoặc số đội đi tiếp mỗi bảng.');
        }
        // Số đội tối đa ở bước 2 không còn đủ cho cấu hình bảng mới thì nâng lên mức nhỏ nhất hợp lệ (máy chủ làm y như vậy).
        function syncMaxTeams() {
            if (selectedFormat !== 'HYBRID') return;
            var sel = document.getElementById('tMaxTeams');
            var need = minHybridTeams(groupCount, advancing);
            if ((parseInt(sel.value, 10) || 0) < need) sel.value = String(need);
        }

        var payload = {
            name: name,
            description: document.getElementById('tDesc').value,
            gameId: gameId,
            organizationId: parseInt(document.getElementById('tOrganizerUnit').value, 10) || null,
            location: '',
            format: selectedFormat,
            hasThirdPlaceMatch: thirdPlace.checked,
            groupCount: groupCount,
            advancingPerGroup: advancing
        };

        // Bấm Lưu hai lần liền (mạng chậm): chỉ gửi một lần, tránh tạo hai giải.
        if (step1Saving) return;
        step1Saving = true;
        try {
            // Đã có bản nháp (người dùng quay lại bước 1) -> SỬA bản nháp đó, không tạo thêm giải mới.
            if (currentTournamentId) {
                await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step1', payload);
                syncMaxTeams();
                document.getElementById('lblTournamentId').textContent = name;
                markSaved(1); switchStep(2);
                Ui.showAlert(flashBox(), 'success', 'Đã cập nhật thông tin giải. Kiểm tra lại thời gian và số đội.');
                return;
            }
            var res = await Api.post('/api/TournamentSetup/step1', payload);
            currentTournamentId = res.tournamentId || res;
            syncMaxTeams();
            document.getElementById('lblTournamentId').textContent = name;
            await banner.flush();
            markSaved(1); switchStep(2);
            Ui.showAlert(flashBox(), 'success', 'Đã khởi tạo bản nháp giải đấu. Tiếp tục cài đặt thời gian và số đội.');
        } catch (err) {
            Ui.applyFieldErrors(step1Form, err.fieldErrors);
            showError(err.message);
        } finally {
            step1Saving = false;
        }
    });

    // TOUR-02: Bước 2 - Timeline & Quy mô
    var step2Form = document.getElementById('step2Form');
    // Luật 4 mốc thời gian, cùng luật với máy chủ (Utils/TournamentTimeline.cs). Báo lỗi NGAY dưới từng ô khi chọn giờ
    // (Ui.liveTimeline), và kiểm lại khi bấm Lưu. Lịch chọn ngày không cho chọn mốc đã qua.
    var HOUR = 3600 * 1000;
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
    var timeline = Ui.liveTimeline(['tRegOpen', 'tRegClose', 'tStart', 'tEnd'], timelineRules);
    step2Form.addEventListener('submit', async function (e) {
        e.preventDefault();
        Ui.clearAlert(flashBox());
        if (!currentTournamentId) return showError('Chưa có mã giải đấu — hãy hoàn thành bước 1 trước.');

        var open = readDate('tRegOpen'), close = readDate('tRegClose'), start = readDate('tStart'), end = readDate('tEnd');
        if (!timeline.check()) return showError('Mốc thời gian chưa hợp lệ — xem thông báo đỏ dưới từng ô.');

        var maxTeams = readInt('tMaxTeams', 4, 128);
        if (maxTeams === null || (maxTeams & (maxTeams - 1)) !== 0)
            return showError('Số đội tối đa phải là lũy thừa của 2, từ 4 đến 128 (4, 8, 16, 32, 64, 128).');
        // Bảng đấu + knockout: cùng luật với máy chủ (UpdateStep2TimelineAsync) — báo trước, chỉ rõ cách sửa.
        if (formatSelect.value === 'HYBRID') {
            var groups = parseInt(document.getElementById('tGroupCount').value, 10);
            var adv = parseInt(document.getElementById('tAdvancingPerGroup').value, 10);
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
    });

    // TOUR-06: Bước 4 - Tài chính
    var step4Form = document.getElementById('step4Form');
    var feeInput = document.getElementById('tEntryFee');
    var bankSelect = document.getElementById('tBankName');
    var numberInput = document.getElementById('tAccountNumber');
    var holderInput = document.getElementById('tAccountName');
    BankAccount.fillSelect(bankSelect);
    BankAccount.wireInputs(numberInput, holderInput);
    // Có lệ phí -> hiện dấu * bắt buộc ở khối tài khoản.
    function syncFeeRequired() {
        document.querySelector('[data-fee-req]').hidden = !(Number(feeInput.value) > 0);
    }
    feeInput.addEventListener('input', syncFeeRequired);
    syncFeeRequired();

    step4Form.addEventListener('submit', async function (e) {
        e.preventDefault();
        Ui.clearAlert(flashBox());
        Ui.clearFieldErrors(step4Form);
        if (!currentTournamentId) return;

        var feeRaw = (feeInput.value || '0').trim();
        if (!/^\d+$/.test(feeRaw) || Number(feeRaw) > 100000000)
            return showError('Lệ phí tham gia phải là số nguyên từ 0 đến 100.000.000 VNĐ.');
        var fee = Number(feeRaw);
        holderInput.value = BankAccount.normalizeHolder(holderInput.value);
        var bad = BankAccount.validate(fee, bankSelect.value, numberInput.value, holderInput.value);
        if (bad) {
            var errs = {}; errs[bad.field] = bad.message;
            Ui.applyFieldErrors(step4Form, errs);
            return showError(bad.message);
        }

        try {
            await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step4-finance', {
                entryFee: fee,
                bankName: bankSelect.value,
                accountNumber: numberInput.value.trim(),
                accountName: holderInput.value,
                prizePoolDescription: document.getElementById('tPrize').value
            });
            markSaved(4);
            switchStep(5);
        } catch (err) {
            showError(err.message);
        }
    });

    // Bước 5 - Thể lệ & bộ luật (soạn trên web / tải PDF / chọn bộ luật) — bỏ qua được, sửa sau ở Sửa thông tin.
    document.getElementById('saveStep5').addEventListener('click', async function () {
        if (!currentTournamentId || !rulesEditor) { markSaved(5); return switchStep(6); }
        var btn = this;
        btn.disabled = true;
        try {
            var r = await rulesEditor.save();
            if (r.messages.length) Ui.showAlert(flashBox(), 'success', r.messages.join(' '));
            markSaved(5); switchStep(6);
        } catch (err) {
            showError(err.message || 'Không lưu được thể lệ.');
        } finally {
            btn.disabled = false;
        }
    });
    document.getElementById('skipStep5').addEventListener('click', function () { markSaved(5); switchStep(6); });

    // Nút "← Quay lại" ở mỗi bước: về bước trước, giữ nguyên dữ liệu đã nhập (lưu lại sẽ cập nhật bản nháp).
    document.querySelectorAll('[data-back]').forEach(function (b) {
        b.addEventListener('click', function () { Ui.clearAlert(flashBox()); switchStep(parseInt(b.dataset.back, 10)); });
    });

    // TOUR-07: Bước 6 - Yêu cầu hồ sơ & lưu bản nháp. Góp ý 25/11: tạo giải xong KHÔNG công bố ngay — giải ở trạng thái
    // Bản nháp (còn sửa được); người tạo xem lại rồi bấm "Xuất bản giải" (có hộp xác nhận) ở trang Quản lý giải.
    var step5Form = document.getElementById('step5Form');
    step5Form.addEventListener('submit', async function (e) {
        e.preventDefault();
        if (!currentTournamentId) return;

        try {
            await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step6-requirements', {
                requireStudentCard: document.getElementById('chkStudentCard').checked,
                requirePaymentBill: document.getElementById('chkPaymentProof').checked,
                requireIgnVerify: document.getElementById('chkIgn').checked
            });
            // Vào trang Quản lý giải (Trạng thái & xuất bản): thấy các điều kiện xuất bản và nút "Xuất bản giải".
            Ui.setFlash('Đã lưu giải ở trạng thái Bản nháp — giải chưa hiện với mọi người. Kiểm tra các điều kiện bên dưới, sửa thông tin nếu cần, rồi bấm "Xuất bản giải" để công bố.', 'success');
            location.href = '/tournament/manage.html?id=' + currentTournamentId;

        } catch (err) {
            showError(err.message);
        }
    });
});

// TOUR-05: Bước 3 - Cấu hình Best-of
var BO_CHOICES = [1, 3, 5, 7];
var step3Rounds = [];

// Bước 3: lấy các vòng knockout thật của giải (theo thể thức + số đội đã lưu) rồi hiện ô chọn BO cho từng vòng.
async function loadStep3() {
    var box = document.getElementById('boRounds');
    if (!box || !currentTournamentId) return;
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

async function submitStep3() {
    if (!currentTournamentId) return;
    var configs = [];
    var invalid = false;
    document.querySelectorAll('#boRounds select[data-round]').forEach(function (sel) {
        var bo = parseInt(sel.value, 10);
        var round = parseInt(sel.dataset.round, 10);
        var ok = BO_CHOICES.indexOf(bo) >= 0 && round >= 1;
        sel.classList.toggle('is-invalid', !ok);
        if (!ok) invalid = true;
        configs.push({ stageOrder: round, roundNo: round, roundName: '', bestOf: bo });
    });
    if (invalid) { showError('Best of chỉ được là 1, 3, 5 hoặc 7.'); return; }
    if (step3Rounds.length && configs.length !== step3Rounds.length) { showError('Hãy chọn Best of cho đủ tất cả các vòng.'); return; }
    var payload = { roundConfigs: configs };

    try {
        await Api.put('/api/TournamentSetup/' + currentTournamentId + '/step3-bo-config', payload);
        markSaved(3); switchStep(4);
    } catch (err) {
        showError(err.message);
    }
}

// Chuyển tab trong Wizard
// Bước 5: khối Thể lệ & bộ luật (js/rules-editor.js), dựng một lần khi lần đầu vào bước 5.
var rulesEditor = null;
async function loadStep5() {
    if (rulesEditor || !currentTournamentId) return;
    try { rulesEditor = await RulesEditor.mount(document.getElementById('rulesRoot'), currentTournamentId); }
    catch (e) { document.getElementById('rulesRoot').innerHTML = '<div class="hint">Không tải được phần thể lệ — có thể bỏ qua và bổ sung sau.</div>'; }
}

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
        var panel = document.getElementById('panelStep' + step);
        if (!panel) return;
        ['input', 'change'].forEach(function (ev) { panel.addEventListener(ev, function () { dirtySteps[step] = true; }); });
    })(i);
}

// Vòng bảng rồi loại trực tiếp: số đội tối đa nhỏ nhất hợp lệ (mỗi bảng ≥ 2 đội, vào knockout ≤ một nửa) — cùng luật
// với máy chủ (TournamentSetupService.MinHybridTeams).
function minHybridTeams(groups, advance) {
    var need = Math.max(4, groups * 2, groups * advance * 2), p = 1;
    while (p < need) p *= 2;
    return p;
}

function switchStep(stepNum) {
    currentStep = stepNum;
    if (stepNum > maxReached) maxReached = stepNum;
    // Bước 6: giải miễn phí không thu lệ phí nên không có biên lai — bỏ tích và khóa ô "Yêu cầu biên lai" (lỗi 22/11).
    if (stepNum === 6) {
        var free = !(Number((document.getElementById('tEntryFee') || {}).value) > 0);
        var bill = document.getElementById('chkPaymentProof');
        if (bill) {
            // 19/12: ô "Yêu cầu biên lai" cố định theo lệ phí ở bước 4 — có lệ phí thì luôn tích (không bỏ được),
            // miễn phí thì không tích. Máy chủ cũng tự đặt theo lệ phí (TournamentSetupService).
            bill.disabled = true;
            bill.checked = !free;
            bill.title = free ? 'Giải miễn phí nên không cần biên lai' : 'Giải có lệ phí nên bắt buộc nộp biên lai';
        }
    }
    for (var i = 1; i <= 6; i++) {
        var panel = document.getElementById('panelStep' + i);
        var tab = document.getElementById('tabStep' + i);
        if (panel) panel.style.display = (i === stepNum) ? 'block' : 'none';
        if (tab) {
            // Giao diện bước nằm trong site.css: .step-tab.active / .done / .reachable
            var reachable = i <= maxReached && i !== stepNum;
            tab.classList.toggle('active', i === stepNum);
            tab.classList.toggle('done', i < stepNum || (reachable && i < maxReached));
            tab.classList.toggle('reachable', reachable);
            if (reachable) { tab.setAttribute('role', 'button'); tab.tabIndex = 0; tab.title = 'Về bước ' + i; }
            else { tab.removeAttribute('role'); tab.removeAttribute('tabindex'); tab.removeAttribute('title'); }
            if (i === stepNum) tab.setAttribute('aria-current', 'step'); else tab.removeAttribute('aria-current');
        }
    }
    window.scrollTo({ top: 0, behavior: 'smooth' });
    if (stepNum === 3) loadStep3();
    if (stepNum === 5) loadStep5();
}
