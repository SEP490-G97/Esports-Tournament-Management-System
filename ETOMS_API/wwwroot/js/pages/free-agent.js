(function () {
    var flash = function () { return document.getElementById('flash'); };
    var me = null;

    function showError(message) {
        Ui.showAlert(flash(), 'danger', message);
        flash().scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    }

    // Không có lựa chọn hợp lệ thì khóa form và ghi rõ lý do, KHÔNG điền giá trị giả.
    function lockForm(selectId, message, linkHtml) {
        var select = document.getElementById(selectId);
        select.innerHTML = '<option value="">' + Ui.escapeHtml(message) + '</option>';
        select.disabled = true;
        var form = select.closest('form');
        form.querySelectorAll('input, textarea, button[type="submit"]').forEach(function (el) { el.disabled = true; });
        if (linkHtml) select.insertAdjacentHTML('afterend', '<div class="hint mt-1">' + linkHtml + '</div>');
    }

    // Đội mình làm đội trưởng (theo tựa game) — để hiện nút "Mời vào đội" trên tin tìm đội cùng game.
    var captainTeamByGame = {};
    // Đội mình đang ở (theo tựa game, mỗi game tối đa một đội) — tin tuyển của chính đội mình / cùng game thì không hiện "Ứng tuyển".
    var myTeamByGame = {};
    // Đội mình đã nộp đơn ứng tuyển và đang chờ — tin của đội đó hiện "Đã ứng tuyển" thay cho nút.
    var appliedTeamIds = {};

    async function loadMyApplications() {
        if (!me || me.role !== 'PLAYER') return;
        try {
            var fresh = {};
            (await Api.get('/api/Recruitment/my-applications') || []).forEach(function (a) { fresh[a.teamId] = true; });
            appliedTeamIds = fresh;   // gán lại cả bộ: đơn đã được duyệt / từ chối / rút thì nút "Ứng tuyển" hiện lại
        } catch (e) { /* không tải được thì vẫn hiện nút; máy chủ chặn nộp trùng */ }
    }

    // Các đội mình đang ở → myTeamByGame, captainTeamByGame. Trả về danh sách đội mình làm đội trưởng.
    async function loadMyTeams() {
        var all = await Api.get('/api/teams/my-teams') || [];
        var mine = {}, captain = {};
        all.forEach(function (t) {
            if (!t.gameId) return;
            mine[t.gameId] = t;
            if (t.isCaptain) captain[t.gameId] = t;
        });
        myTeamByGame = mine;
        captainTeamByGame = captain;
        return all.filter(function (t) { return t.isCaptain; });
    }

    async function loadSelectOptions() {
        // LFP: chỉ đội mình làm ĐỘI TRƯỞNG mới được đăng tin tuyển (FA-01).
        try {
            var teams = await loadMyTeams();
            if (teams.length > 0) {
                document.getElementById('lfpTeamId').innerHTML = '<option value="">-- Chọn đội --</option>' + teams.map(function (t) {
                    return '<option value="' + t.teamId + '">' + Ui.escapeHtml(t.name) + ' [' + Ui.escapeHtml(t.tag) + '] · ' + Ui.escapeHtml(t.gameTitle) + '</option>';
                }).join('');
            } else {
                lockForm('lfpTeamId', 'Bạn chưa là đội trưởng đội nào',
                    'Chỉ đội trưởng được đăng tin tuyển. <a href="/team/create.html">Tạo đội mới</a> · <a href="/team/mine.html">Các đội của tôi</a>');
            }
        } catch (e) {
            lockForm('lfpTeamId', 'Không tải được danh sách đội', Ui.escapeHtml(e.message || ''));
        }

        try {
            var games = await Api.get('/api/teams/games');
            if (Array.isArray(games) && games.length > 0) {
                document.getElementById('lftGameId').innerHTML = '<option value="">-- Chọn tựa game --</option>' + games.map(function (g) {
                    return '<option value="' + g.gameId + '">' + Ui.escapeHtml(g.title) + '</option>';
                }).join('');
            } else {
                lockForm('lftGameId', 'Chưa có tựa game nào đang mở');
            }
        } catch (e) {
            lockForm('lftGameId', 'Không tải được danh sách game', Ui.escapeHtml(e.message || ''));
        }
    }

    function formatDate(value) {
        if (!value) return '';
        var d = new Date(/Z$/.test(value) ? value : value + 'Z');
        return isNaN(d.getTime()) ? '' : d.toLocaleDateString('vi-VN');
    }

    // Bảng tin theo loại (LFP / LFT), mỗi loại một khung riêng.
    // quiet = cập nhật thời gian thực: giữ bảng cũ tới khi có dữ liệu mới (không chớp dòng "Đang tải").
    async function loadBoard(type, quiet) {
        var container = document.getElementById(type === 'LFP' ? 'board-lfp' : 'board-lft');
        if (!quiet) container.innerHTML = '<div class="empty"><h3>Đang tải bảng tin...</h3></div>';
        try {
            var res = await Api.get('/api/Recruitment/board?PostType=' + type + '&PageIndex=1&PageSize=20');
            var items = res.data || [];
            if (!items.length) {
                container.innerHTML = '<div class="empty"><h3>Chưa có tin đăng nào</h3><p>' +
                    (type === 'LFP' ? 'Chưa đội nào đang tuyển thành viên.' : 'Chưa tuyển thủ nào đăng tin tìm đội.') + '</p></div>';
                return;
            }
            var canApply = me && me.role === 'PLAYER';
            container.innerHTML = items.map(function (item) {
                // Tên đội -> hồ sơ đội; tên người đăng -> hồ sơ công khai của tuyển thủ (ai cũng xem được).
                var target = item.teamName
                    ? 'Đội: <a href="/team/details.html?id=' + Number(item.teamId) + '"><b>' + Ui.escapeHtml(item.teamName) + (item.teamTag ? ' [' + Ui.escapeHtml(item.teamTag) + ']' : '') + '</b></a> · ' + Ui.escapeHtml(item.gameTitle || '')
                    : 'Tựa game: <b>' + Ui.escapeHtml(item.gameTitle || 'Chung') + '</b>';
                return '<article class="fa-post"><div style="flex:1;min-width:240px">' +
                    '<span class="badge ' + (type === 'LFP' ? 'badge-active' : 'badge-gold') + '">' + type + '</span> ' +
                    '<span class="hint">' + target + '</span>' +
                    '<h4>' + Ui.escapeHtml(item.title) + '</h4>' +
                    '<p>' + Ui.escapeHtml(item.content) + '</p>' +
                    '<small>Người đăng: <a href="/profile/public.html?id=' + Number(item.authorAccountId) + '">' + Ui.escapeHtml(item.authorName) + '</a>' + (formatDate(item.createdAt) ? ' · ' + formatDate(item.createdAt) : '') + '</small>' +
                    '</div>' +
                    actionHtml(type, item, canApply) +
                    '</article>';
            }).join('');
            container.querySelectorAll('[data-apply]').forEach(function (btn) {
                btn.addEventListener('click', function () { applyPost(Number(btn.dataset.apply), btn); });
            });
            container.querySelectorAll('[data-invite]').forEach(function (btn) {
                btn.addEventListener('click', function () { invitePlayer(btn); });
            });
        } catch (err) {
            container.innerHTML = '<div class="empty"><h3>Không tải được bảng tin</h3><p>' + Ui.escapeHtml(err.message) + '</p></div>';
        }
    }

    function actionHtml(type, item, canApply) {
        // Tin tìm đội: luôn có nút xem hồ sơ tuyển thủ (rank, game, lịch sử thi đấu) trước khi quyết định mời.
        var profile = type === 'LFT'
            ? '<a class="btn btn-ghost" href="/profile/public.html?id=' + Number(item.authorAccountId) + '">Xem hồ sơ</a>' : '';
        return '<div class="fa-actions">' + profile + actionButton(type, item, canApply) + '</div>';
    }

    function actionButton(type, item, canApply) {
        if (!me || Number(item.authorAccountId) === Number(me.userId)) return '';
        if (type === 'LFP' && canApply) {
            // Đã ở trong đội này, hoặc đã có đội khác cùng tựa game (BR-TEAM-01): máy chủ sẽ từ chối, nên nói rõ thay vì hiện nút.
            var mineInGame = myTeamByGame[item.gameId];
            if (mineInGame && Number(mineInGame.teamId) === Number(item.teamId)) return '<span class="badge badge-soft">Đội của bạn</span>';
            if (mineInGame) return '<span class="hint fa-why">Bạn đã ở đội ' + Ui.escapeHtml(mineInGame.name) + ' của ' + Ui.escapeHtml(item.gameTitle || 'tựa game này') + ' (mỗi tựa game chỉ ở một đội).</span>';
            return appliedTeamIds[item.teamId]
                ? '<span class="badge badge-soft">Đã ứng tuyển · chờ duyệt</span>'
                : '<button type="button" class="btn btn-primary" data-apply="' + Number(item.postId) + '">Ứng tuyển</button>';
        }
        // Tin tìm đội (LFT): đội trưởng của đội cùng tựa game mời thẳng tuyển thủ (FA — mời tuyển thủ tự do).
        var team = type === 'LFT' && captainTeamByGame[item.gameId];
        if (team) {
            return '<button type="button" class="btn btn-primary" data-invite="' + Number(item.authorAccountId) + '" data-team="' + Number(team.teamId) +
                '" data-team-name="' + Ui.escapeHtml(team.name) + '" data-player="' + Ui.escapeHtml(item.authorName) + '">Mời vào đội</button>';
        }
        // Không mời được: nói rõ lý do thay vì để trống (mỗi đội thuộc một tựa game).
        if (type === 'LFT') {
            return '<span class="hint fa-why">Chỉ đội trưởng một đội ' + Ui.escapeHtml(item.gameTitle || 'cùng tựa game') + ' mới mời được tuyển thủ này.</span>';
        }
        return '';
    }

    async function invitePlayer(button) {
        var ok = await window.etomsConfirm('Mời ' + button.dataset.player + ' vào đội ' + button.dataset.teamName + '? Người được mời sẽ nhận thông báo và tự chấp nhận hoặc từ chối.',
            { title: 'Mời vào đội', okText: 'Gửi lời mời' });
        if (!ok) return;
        button.disabled = true;
        try {
            var res = await Api.post('/api/Recruitment/invite', { teamId: Number(button.dataset.team), playerAccountId: Number(button.dataset.invite) });
            Ui.showAlert(flash(), 'success', res.message || 'Đã gửi lời mời.');
            button.outerHTML = '<span class="badge badge-soft">Đã mời · chờ trả lời</span>';
        } catch (err) {
            showError(err.message || 'Không gửi được lời mời.');
            button.disabled = false;
        }
    }

    // FA-04: ứng tuyển theo tin LFP — lời nhắn không bắt buộc, tối đa 500 ký tự (khớp máy chủ).
    async function applyPost(postId, button) {
        var message = await window.etomsPrompt('Lời nhắn gửi đội trưởng (không bắt buộc):', {
            title: 'Ứng tuyển vào đội', required: false, maxLength: 500, okText: 'Gửi đơn',
            placeholder: 'Giới thiệu ngắn về bạn, vị trí, thời gian có thể luyện tập...'
        });
        if (message === null) return;
        button.disabled = true;
        try {
            await Api.post('/api/Recruitment/apply', { postId: postId, message: message });
            Ui.showAlert(flash(), 'success', 'Đã nộp đơn ứng tuyển. Đơn đang chờ đội trưởng duyệt.');
            button.outerHTML = '<span class="badge badge-soft">Đã ứng tuyển · chờ duyệt</span>';
        } catch (err) {
            showError(err.message || 'Không nộp được đơn ứng tuyển.');
            button.disabled = false;
        }
    }

    // Kiểm tra phía trình duyệt — cùng luật với DataAnnotations của CreateLFPPostDto / CreateLFTPostDto.
    function validatePost(form, fields) {
        var errors = {};
        fields.forEach(function (f) {
            var el = document.getElementById(f.id);
            var value = (el.value || '').trim();
            if (f.select) { if (!value) errors[f.key] = f.required; return; }
            if (f.required && !value) errors[f.key] = f.required;
            else if (f.min && value && value.length < f.min) errors[f.key] = f.label + ' phải từ ' + f.min + ' đến ' + f.max + ' ký tự.';
            else if (value.length > f.max) errors[f.key] = f.label + ' tối đa ' + f.max + ' ký tự.';
        });
        Ui.clearFieldErrors(form);
        Ui.applyFieldErrors(form, errors);
        return Object.keys(errors).length === 0;
    }

    function wirePostForm(formId, url, fields, buildPayload, successText, tab) {
        var form = document.getElementById(formId);
        form.addEventListener('submit', async function (e) {
            e.preventDefault();
            Ui.clearAlert(flash());
            if (!validatePost(form, fields)) return;
            var submit = form.querySelector('button[type="submit"]');
            submit.disabled = true;
            try {
                await Api.post(url, buildPayload());
                form.reset();
                Ui.showAlert(flash(), 'success', successText);
                await loadBoard(tab);
            } catch (err) {
                Ui.applyFieldErrors(form, err.fieldErrors);
                showError(err.message || 'Không đăng được tin.');
            } finally {
                submit.disabled = false;
            }
        });
    }

    function switchTab(type) {
        document.querySelectorAll('.fa-tabs [data-tab]').forEach(function (b) {
            b.setAttribute('aria-selected', b.dataset.tab === type ? 'true' : 'false');
            b.setAttribute('aria-pressed', b.dataset.tab === type ? 'true' : 'false');
        });
        document.getElementById('panel-lfp').hidden = type !== 'LFP';
        document.getElementById('panel-lft').hidden = type !== 'LFT';
        try { history.replaceState(null, '', '#' + type.toLowerCase()); } catch (e) { }
    }

    document.addEventListener('DOMContentLoaded', async function () {
        me = await Ui.requireAuth(['PLAYER']);   // BTC/Admin không có đội nên không dùng Tìm đội
        if (!me) return;
        Ui.consumeFlash(flash());

        document.querySelectorAll('.fa-tabs [data-tab]').forEach(function (b) {
            b.addEventListener('click', function () { switchTab(b.dataset.tab); });
        });
        switchTab(location.hash === '#lft' ? 'LFT' : 'LFP');

        wirePostForm('lfpForm', '/api/Recruitment/lfp', [
            { id: 'lfpTeamId', key: 'TeamId', select: true, required: 'Vui lòng chọn đội tuyển.' },
            { id: 'lfpRequiredRole', key: 'RequiredRole', label: 'Vị trí cần tuyển', required: 'Vui lòng nhập vị trí cần tuyển.', min: 2, max: 50 },
            { id: 'lfpRequiredRank', key: 'RequiredRank', label: 'Rank yêu cầu', required: 'Vui lòng nhập rank yêu cầu.', max: 50 },
            { id: 'lfpDescription', key: 'Description', label: 'Mô tả', max: 1000 }
        ], function () {
            return {
                teamId: parseInt(document.getElementById('lfpTeamId').value, 10),
                requiredRole: document.getElementById('lfpRequiredRole').value.trim(),
                requiredRank: document.getElementById('lfpRequiredRank').value.trim(),
                description: document.getElementById('lfpDescription').value.trim()
            };
        }, 'Đã đăng tin tuyển thành viên.', 'LFP');

        wirePostForm('lftForm', '/api/Recruitment/lft', [
            { id: 'lftGameId', key: 'GameId', select: true, required: 'Vui lòng chọn tựa game.' },
            { id: 'lftPreferredRole', key: 'PreferredRole', label: 'Vị trí sở trường', required: 'Vui lòng nhập vị trí sở trường.', min: 2, max: 50 },
            { id: 'lftCurrentRank', key: 'CurrentRank', label: 'Rank hiện tại', required: 'Vui lòng nhập rank hiện tại.', max: 50 },
            { id: 'lftDescription', key: 'Description', label: 'Mô tả', max: 1000 }
        ], function () {
            return {
                gameId: parseInt(document.getElementById('lftGameId').value, 10),
                preferredRole: document.getElementById('lftPreferredRole').value.trim(),
                currentRank: document.getElementById('lftCurrentRank').value.trim(),
                description: document.getElementById('lftDescription').value.trim()
            };
        }, 'Đã đăng tin tìm đội.', 'LFT');

        if (me.role === 'PLAYER') await Promise.all([loadSelectOptions(), loadMyApplications()]);
        await Promise.all([loadBoard('LFP'), loadBoard('LFT')]);

        // Thời gian thực: có tin mới / tin bị đóng (RecruitmentPost) hoặc đơn ứng tuyển của mình được duyệt, từ chối
        // (TeamMember) thì hai bảng tin tự vẽ lại, không cần F5. Form đăng tin không bị đụng tới.
        if (window.EtomsLive) EtomsLive.watch(['recruitmentpost:*', 'teammember:*'], async function () {
            if (me.role === 'PLAYER') {
                try { await loadMyTeams(); } catch (e) { /* giữ dữ liệu cũ */ }
                await loadMyApplications();
            }
            await Promise.all([loadBoard('LFP', true), loadBoard('LFT', true)]);
        });
    });
})();
