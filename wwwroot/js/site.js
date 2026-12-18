// Quản lý giao diện Sáng / Tối & nút Bật/Tắt bông tuyết rơi độc lập
(function () {
    let snowAnimId = null;
    let snowflakes = [];
    let snowResizeBound = false;

    function getSavedTheme() {
        try {
            const t = localStorage.getItem('tt_theme') || 'light';
            return (t === 'light' || t === 'dark') ? t : 'light';
        } catch {
            return 'light';
        }
    }

    function getSavedSnow() {
        try {
            return localStorage.getItem('tt_snow') === 'on';
        } catch {
            return false;
        }
    }

    function updateControlStates(theme, snowOn) {
        document.querySelectorAll('.tt-theme-btn').forEach(btn => {
            const isMatch = btn.getAttribute('data-theme-choice') === theme;
            btn.setAttribute('aria-pressed', isMatch ? 'true' : 'false');
        });
        const snowBtn = document.getElementById('btnSnowToggle');
        if (snowBtn) {
            snowBtn.setAttribute('aria-pressed', snowOn ? 'true' : 'false');
        }
    }

    function stopSnowfall() {
        if (snowAnimId !== null) {
            cancelAnimationFrame(snowAnimId);
            snowAnimId = null;
        }
        const canvas = document.getElementById('winterSnowCanvas');
        if (canvas) {
            const ctx = canvas.getContext('2d');
            if (ctx) ctx.clearRect(0, 0, canvas.width, canvas.height);
        }
    }

    function drawSnowflakeCrystal(ctx, x, y, size, angle, strokeColor) {
        ctx.save();
        ctx.translate(x, y);
        ctx.rotate(angle);
        ctx.strokeStyle = strokeColor;
        ctx.lineWidth = Math.max(1, size * 0.16);
        ctx.lineCap = 'round';
        ctx.beginPath();
        for (let a = 0; a < 3; a++) {
            const rad = (a * Math.PI) / 3;
            const dx = Math.cos(rad) * size;
            const dy = Math.sin(rad) * size;
            ctx.moveTo(-dx, -dy);
            ctx.lineTo(dx, dy);
        }
        ctx.stroke();
        ctx.restore();
    }

    function startSnowfall() {
        const canvas = document.getElementById('winterSnowCanvas');
        if (!canvas) return;
        const ctx = canvas.getContext('2d');
        if (!ctx) return;

        if (window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
            return;
        }

        function resizeCanvas() {
            canvas.width = window.innerWidth;
            canvas.height = window.innerHeight;
        }

        resizeCanvas();
        if (!snowResizeBound) {
            window.addEventListener('resize', resizeCanvas);
            snowResizeBound = true;
        }

        const count = window.innerWidth < 768 ? 36 : 62;
        snowflakes = [];
        for (let i = 0; i < count; i++) {
            snowflakes.push({
                x: Math.random() * canvas.width,
                y: Math.random() * canvas.height,
                r: 2.2 + Math.random() * 4.5,
                speedY: 0.55 + Math.random() * 1.15,
                driftAmp: 0.3 + Math.random() * 0.65,
                phase: Math.random() * Math.PI * 2,
                angle: Math.random() * Math.PI,
                rotSpeed: (Math.random() - 0.5) * 0.02,
                alpha: 0.4 + Math.random() * 0.45,
                isCrystal: i % 2 === 0
            });
        }

        if (snowAnimId !== null) cancelAnimationFrame(snowAnimId);

        let tick = 0;
        function renderFrame() {
            if (document.documentElement.getAttribute('data-snow') !== 'on') {
                stopSnowfall();
                return;
            }
            if (document.visibilityState === 'hidden') {
                snowAnimId = requestAnimationFrame(renderFrame);
                return;
            }

            const isDark = document.documentElement.getAttribute('data-theme') === 'dark';
            // Tự điều chỉnh màu bông tuyết rõ đẹp trên cả nền Sáng (xanh băng dịu) và nền Tối (trắng tuyết)
            const rgb = isDark ? '240, 249, 255' : '96, 165, 250';

            ctx.clearRect(0, 0, canvas.width, canvas.height);
            tick += 0.012;

            for (let i = 0; i < snowflakes.length; i++) {
                const f = snowflakes[i];
                f.y += f.speedY;
                f.x += Math.sin(tick + f.phase) * f.driftAmp;
                f.angle += f.rotSpeed;

                if (f.y > canvas.height + 10) {
                    f.y = -10;
                    f.x = Math.random() * canvas.width;
                }
                if (f.x > canvas.width + 10) f.x = -10;
                if (f.x < -10) f.x = canvas.width + 10;

                if (f.isCrystal) {
                    drawSnowflakeCrystal(ctx, f.x, f.y, f.r, f.angle, `rgba(${rgb}, ${f.alpha})`);
                } else {
                    ctx.beginPath();
                    const grad = ctx.createRadialGradient(f.x, f.y, 0, f.x, f.y, f.r);
                    grad.addColorStop(0, `rgba(${rgb}, ${f.alpha})`);
                    grad.addColorStop(1, `rgba(${rgb}, 0)`);
                    ctx.fillStyle = grad;
                    ctx.arc(f.x, f.y, f.r, 0, Math.PI * 2);
                    ctx.fill();
                }
            }

            snowAnimId = requestAnimationFrame(renderFrame);
        }

        snowAnimId = requestAnimationFrame(renderFrame);
    }

    window.setAppTheme = function (theme) {
        if (theme !== 'light' && theme !== 'dark') theme = 'light';
        document.documentElement.setAttribute('data-theme', theme);
        document.documentElement.setAttribute('data-bs-theme', theme);
        try { localStorage.setItem('tt_theme', theme); } catch { }
        updateControlStates(theme, document.documentElement.getAttribute('data-snow') === 'on');
    };

    window.toggleSnowEffect = function () {
        const nextOn = document.documentElement.getAttribute('data-snow') !== 'on';
        document.documentElement.setAttribute('data-snow', nextOn ? 'on' : 'off');
        try { localStorage.setItem('tt_snow', nextOn ? 'on' : 'off'); } catch { }
        updateControlStates(getSavedTheme(), nextOn);
        if (nextOn) {
            startSnowfall();
        } else {
            stopSnowfall();
        }
    };

    document.addEventListener('DOMContentLoaded', function () {
        const theme = getSavedTheme();
        const snowOn = getSavedSnow();
        document.documentElement.setAttribute('data-theme', theme);
        document.documentElement.setAttribute('data-bs-theme', theme);
        document.documentElement.setAttribute('data-snow', snowOn ? 'on' : 'off');
        updateControlStates(theme, snowOn);
        if (snowOn) startSnowfall();
    });

    // Hỗ trợ Blazor FreeRoomFinder điền trực tiếp phòng trống + ngày + tiết vào form Đổi lịch dạy bù / Hoạt động lớp
    window.ttSelectFreeRoom = function (roomId, dateStr, startP, endP, roomSelectId, dateInputId, startSelectId, endSelectId, customLocId) {
        if (roomSelectId) {
            const roomEl = document.getElementById(roomSelectId);
            if (roomEl) {
                roomEl.value = String(roomId);
                roomEl.dispatchEvent(new Event('change', { bubbles: true }));
                roomEl.classList.add('is-valid');
                setTimeout(() => roomEl.classList.remove('is-valid'), 1800);
            }
        }
        if (dateInputId && dateStr) {
            const dEl = document.getElementById(dateInputId);
            if (dEl) {
                dEl.value = dateStr;
                dEl.dispatchEvent(new Event('change', { bubbles: true }));
            }
        }
        if (startSelectId && startP) {
            const sEl = document.getElementById(startSelectId);
            if (sEl) sEl.value = String(startP);
        }
        if (endSelectId && endP) {
            const eEl = document.getElementById(endSelectId);
            if (eEl) eEl.value = String(endP);
        }
        if (customLocId) {
            const cEl = document.getElementById(customLocId);
            if (cEl) cEl.value = '';
        }
    };
})();
