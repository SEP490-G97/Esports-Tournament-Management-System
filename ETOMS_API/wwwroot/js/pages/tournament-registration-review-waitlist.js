(function () {
    function render(root, items, summary, context) {
        var capacity = document.getElementById('registration-capacity');
        // Chỉ hiện nút khi thật sự có đội trong hàng chờ; hết suất thì nút khóa kèm lý do.
        if (summary.waitlistCount > 0) {
            capacity.insertAdjacentHTML('beforeend',
                '<button type="button" class="btn btn-primary mt-2" id="promote-first">Đôn đội đầu hàng chờ</button>' +
                (summary.availableSlots < 1 ? '<div class="field-hint">Chưa có suất trống để đôn.</div>' : ''));
            var promoteFirst = document.getElementById('promote-first');
            promoteFirst.disabled = summary.availableSlots < 1;
            promoteFirst.addEventListener('click', function () {
                promote(promoteFirst, context, null);
            });
        }

        items.forEach(function (item) {
            var card = root.querySelector('article[data-registration-id="' + item.registrationId + '"]');
            if (!card) return;
            var message = '';
            if (item.status === 'WAITLISTED') {
                message = '<p class="field-hint mt-3">Vị trí hàng chờ: ' +
                    Number(item.waitlistPosition) + '.</p>' +
                    '<button type="button" class="btn btn-ghost" data-promote-registration="' +
                    item.registrationId + '"' + (summary.availableSlots < 1 ? ' disabled' : '') +
                    '>Đôn đội này thủ công</button>';
            } else if (item.status === 'PENDING' && item.waitlistExpiresAt) {
                message = '<p class="field-hint mt-3">Được mời nhận suất; đội trưởng cần xác nhận trước ' +
                    Ui.escapeHtml(Ui.fmtDateTime(item.waitlistExpiresAt)) + '.</p>';
            }
            card.querySelector('.registration-waitlist-actions').innerHTML = message;
        });
        root.querySelectorAll('[data-promote-registration]').forEach(function (button) {
            button.addEventListener('click', function () {
                promote(button, context, Number(button.dataset.promoteRegistration));
            });
        });
    }

    async function promote(button, context, registrationId) {
        var confirmation = registrationId === null
            ? 'Gửi lời mời suất trống cho đội đầu hàng chờ (theo thứ tự gửi đơn)? Đội trưởng có 24 giờ để xác nhận.'
            : 'Gửi lời mời suất trống cho đội đã chọn, kể cả khi không đứng đầu hàng chờ? Đội trưởng có 24 giờ để xác nhận.';
        if (!(await window.etomsConfirm(confirmation, { title: 'Mời đội vào suất trống', okText: 'Gửi lời mời' }))) return;
        button.disabled = true;
        try {
            var response = await Api.post('/api/tournaments/' + context.tournamentId + '/waitlist/promote', {
                registrationId: registrationId
            });
            Ui.showAlert(context.flash, 'success', response.message || 'Đã gửi lời mời nhận suất.');
            await context.reload();
        } catch (error) {
            Ui.showAlert(context.flash, 'danger', error.message || 'Không thể đôn đội.');
            button.disabled = false;
        }
    }

    window.RegistrationReviewWaitlist = { render: render };
})();
