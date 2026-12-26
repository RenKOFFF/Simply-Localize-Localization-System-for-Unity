mergeInto(LibraryManager.library, {
    SimplyLocalize_StartPackSync: function(path) {
        try {
            // syncfs can report success when there is only an in-memory mount.
            if (typeof FS === 'undefined' || typeof IDBFS === 'undefined' || typeof indexedDB === 'undefined')
                return 0;
            var mount = FS.lookupPath(UTF8ToString(path)).node.mount;
            if (!mount || mount.type !== IDBFS || typeof mount.type.syncfs !== 'function') return 0;
            var request = { status: 0 };
            Module['slPackSync'] = request;
            FS.syncfs(false, function(error) { request.status = error ? -1 : 1; });
            return 1;
        } catch (error) {
            return 0;
        }
    },

    SimplyLocalize_PackSyncStatus: function() {
        var request = Module['slPackSync'];
        return request ? request.status : -1;
    },

    SimplyLocalize_PickPack: function(limit) {
        if (Module['slPackPicker'] || typeof document === 'undefined' || !document.body ||
            typeof FileReader === 'undefined' || typeof TextDecoder === 'undefined') return 0;

        var input = document.createElement('input');
        var state = { status: 0, bytes: null };
        var reader = null;
        var timer = 0;
        // Older browsers may restore focus without sending the file input's cancel event.
        var returned = function() {
            timer = setTimeout(function() {
                if (!reader && !input.files.length && !state.status) state.status = -1;
            }, 500);
        };
        state.close = function() {
            clearTimeout(timer);
            window.removeEventListener('focus', returned);
            input.onchange = input.oncancel = null;
            if (input.parentNode) input.parentNode.removeChild(input);
            if (reader && reader.readyState === 1) reader.abort();
            state.bytes = null;
        };
        try {
            input.type = 'file';
            input.accept = '.slang.json';
            input.style.display = 'none';
            if (!('oncancel' in input)) window.addEventListener('focus', returned);
            input.oncancel = function() { state.status = -1; };
            input.onchange = function() {
                var file = input.files[0];
                if (!file) { state.status = -1; return; }
                if (!/\.slang\.json$/i.test(file.name)) { state.status = -2; return; }
                if (file.size > limit) { state.status = -3; return; }
                if (!file.size) { state.status = -5; return; }
                try {
                    reader = new FileReader();
                    reader.onerror = reader.onabort = function() { state.status = -5; };
                    reader.onload = function() {
                        var bytes = new Uint8Array(reader.result);
                        if (bytes.length !== file.size || bytes.length > limit) { state.status = -5; return; }
                        try { new TextDecoder('utf-8', { fatal: true }).decode(bytes); }
                        catch (error) { state.status = -4; return; }
                        state.bytes = bytes;
                        state.status = bytes.length;
                    };
                    reader.readAsArrayBuffer(file);
                } catch (error) { state.status = -5; }
            };
            document.body.appendChild(input);
            Module['slPackPicker'] = state;
            if (typeof input.showPicker === 'function') input.showPicker();
            else input.click();
            return 1;
        } catch (error) {
            state.close();
            Module['slPackPicker'] = null;
            return 0;
        }
    },

    SimplyLocalize_PackStatus: function() {
        var state = Module['slPackPicker'];
        return state ? state.status : -5;
    },

    SimplyLocalize_CopyPack: function(target, length) {
        var state = Module['slPackPicker'];
        target = target >>> 0;
        if (!target || !state || !state.bytes || state.bytes.length !== length || target + length > HEAPU8.length) return 0;
        HEAPU8.set(state.bytes, target);
        return length;
    },

    SimplyLocalize_ClosePackPicker: function() {
        var state = Module['slPackPicker'];
        Module['slPackPicker'] = null;
        if (state) state.close();
    }
});
