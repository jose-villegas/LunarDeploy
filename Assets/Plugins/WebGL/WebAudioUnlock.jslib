// Browsers keep the Web Audio context suspended until a user activation. Unity resumes it on
// mousedown/touchstart, but touchstart is not an activation on mobile (only the finger lifting is),
// so a player who drags straight into the game stays silent. These resume on the events that count.
mergeInto(LibraryManager.library, {
    WebAudioUnlock_Install: function () {
        if (typeof WEBAudio === "undefined" || !WEBAudio.audioContext) {
            return;
        }

        var resume = function () {
            var context = WEBAudio.audioContext;
            if (context.state !== "running" && context.state !== "closed") {
                context.resume().catch(function () {});
            }
        };

        ["touchend", "pointerup", "click", "keydown"].forEach(function (name) {
            window.addEventListener(name, resume, true);
        });
    },
});
