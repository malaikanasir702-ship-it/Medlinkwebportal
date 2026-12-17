(function (window) {
    'use strict';

    const BLOCKED_MESSAGE = 'Sharing phone numbers or personal contact details is not allowed for your safety and privacy.';
    const MESSAGING_LINK_REGEX = /(?:https?:\/\/)?(?:www\.)?(?:wa\.me|api\.whatsapp\.com|chat\.whatsapp\.com|whatsapp\.com|t\.me|telegram\.me)\b/i;
    const DATE_LIKE_REGEX = /^(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{2,4})$/;
    const CANDIDATE_DIGIT_SPAN_REGEX = /(?:\+|00)?\d(?:[\s\-\.\(\)_,*|]*\d){6,}/g;
    const EXPLICIT_PHONE_PREFIX_REGEX = /(?:\+92|0092|92|03)\s*[-./()]?\s*\d{2,3}\s*[-./()]?\s*\d{4,}/;

    const NUMBER_WORDS = new Set([
        'zero', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine',
        'sifar', 'sifr', 'ek', 'aik', 'do', 'teen', 'chaar', 'char', 'paanch', 'panch',
        'chay', 'che', 'chhe', 'saat', 'sat', 'aath', 'ath', 'nau', 'no'
    ]);

    function normalizeUnicodeDigits(input) {
        return input
            .replace(/[\u0660-\u0669]/g, ch => String(ch.charCodeAt(0) - 0x0660))
            .replace(/[\u06F0-\u06F9]/g, ch => String(ch.charCodeAt(0) - 0x06F0));
    }

    function containsSpokenPhoneNumber(input) {
        const tokens = input.toLowerCase().split(/[\s\-,.;:!?/\\()\[\]{}'"]+/);
        let currentDigits = 0;
        let wordTokenCount = 0;
        let pendingMultiplier = 1;

        for (const token of tokens) {
            if (!token) continue;

            if (token === 'double') {
                pendingMultiplier = 2;
                continue;
            }
            if (token === 'triple') {
                pendingMultiplier = 3;
                continue;
            }

            if (NUMBER_WORDS.has(token)) {
                currentDigits += pendingMultiplier;
                wordTokenCount++;
                pendingMultiplier = 1;
            } else if (token === 'oh' && currentDigits > 0) {
                currentDigits += pendingMultiplier;
                wordTokenCount++;
                pendingMultiplier = 1;
            } else if (/^\d+$/.test(token)) {
                currentDigits += token.length * pendingMultiplier;
                pendingMultiplier = 1;
            } else {
                if (currentDigits >= 7 && wordTokenCount >= 2) return true;
                currentDigits = 0;
                wordTokenCount = 0;
                pendingMultiplier = 1;
            }

            if (currentDigits >= 7 && wordTokenCount >= 2) return true;
        }
        return false;
    }

    function validate(message) {
        if (!message || !message.trim()) {
            return { isValid: true, errorMessage: '' };
        }

        const normalized = normalizeUnicodeDigits(message);

        if (MESSAGING_LINK_REGEX.test(normalized)) {
            return { isValid: false, errorMessage: BLOCKED_MESSAGE };
        }

        if (EXPLICIT_PHONE_PREFIX_REGEX.test(normalized)) {
            return { isValid: false, errorMessage: BLOCKED_MESSAGE };
        }

        const matches = normalized.match(CANDIDATE_DIGIT_SPAN_REGEX) || [];
        for (const rawMatch of matches) {
            const raw = rawMatch.trim();
            if (DATE_LIKE_REGEX.test(raw)) continue;

            const digitsOnly = raw.replace(/\D/g, '');
            if (digitsOnly.length >= 8) {
                return { isValid: false, errorMessage: BLOCKED_MESSAGE };
            }
            if (digitsOnly.length === 7 && (raw.startsWith('+') || digitsOnly.startsWith('03') || digitsOnly.startsWith('00'))) {
                return { isValid: false, errorMessage: BLOCKED_MESSAGE };
            }
        }

        if (containsSpokenPhoneNumber(normalized)) {
            return { isValid: false, errorMessage: BLOCKED_MESSAGE };
        }

        return { isValid: true, errorMessage: '' };
    }

    function showNotice(message) {
        let banner = document.getElementById('medlinkMsgValidationToast');
        if (!banner) {
            banner = document.createElement('div');
            banner.id = 'medlinkMsgValidationToast';
            banner.className = 'fixed bottom-24 left-1/2 -translate-x-1/2 z-[9999] max-w-md w-[90%] bg-rose-600 text-white text-xs font-semibold px-4 py-3 rounded-xl shadow-lg flex items-center gap-2.5 transition-opacity duration-200';
            document.body.appendChild(banner);
        }
        banner.innerHTML = '<i class="fas fa-shield-alt text-sm shrink-0"></i><span></span>';
        banner.querySelector('span').textContent = message;
        banner.style.opacity = '1';
        banner.style.display = 'flex';
        clearTimeout(banner._hideTimer);
        banner._hideTimer = setTimeout(() => {
            banner.style.opacity = '0';
            setTimeout(() => { banner.style.display = 'none'; }, 200);
        }, 4000);
    }

    window.MedLinkMessageValidator = {
        validate,
        showNotice,
        BLOCKED_MESSAGE
    };
})(window);

