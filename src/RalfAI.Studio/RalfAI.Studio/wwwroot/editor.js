// The Monaco editor of the Files view. Monaco is loaded on first use from wwwroot/lib/monaco (no network needed).
// One editor per session view; .NET is told about edits (debounced) and about Ctrl+S, and tells the editor what to show.
window.ralfEditor = (function () {
  var loading = null;

  function load() {
    if (window.monaco) return Promise.resolve();
    if (loading) return loading;
    loading = new Promise(function (resolve, reject) {
      var script = document.createElement('script');
      script.src = 'lib/monaco/vs/loader.js';
      script.onerror = function () { reject(new Error('Monaco could not be loaded.')); };
      script.onload = function () {
        var base = new URL('lib/monaco', document.baseURI).href;
        window.require.config({ paths: { vs: base + '/vs' } });
        // Workers (the editor's background services) are started from a small script that loads Monaco's worker.
        window.MonacoEnvironment = {
          getWorkerUrl: function () {
            var code = "self.MonacoEnvironment={baseUrl:'" + base + "/'};importScripts('" + base + "/vs/base/worker/workerMain.js');";
            return 'data:text/javascript;charset=utf-8,' + encodeURIComponent(code);
          }
        };
        window.require(['vs/editor/editor.main'], function () { resolve(); }, reject);
      };
      document.head.appendChild(script);
    });
    return loading;
  }

  function languageFor(path) {
    if (!path) return 'plaintext';
    var name = path.split('/').pop().toLowerCase();
    var dot = name.lastIndexOf('.');
    var ext = dot >= 0 ? name.substring(dot) : '';
    var languages = monaco.languages.getLanguages();
    for (var i = 0; i < languages.length; i++) {
      var l = languages[i];
      if ((l.extensions || []).indexOf(ext) >= 0 || (l.filenames || []).indexOf(name) >= 0) return l.id;
    }
    return 'plaintext';
  }

  function theme() {
    return window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches ? 'vs' : 'vs-dark';
  }

  return {
    // Creates the editor in `host` and returns a handle id.
    create: async function (host, dotnet, text, path) {
      await load();
      var editor = monaco.editor.create(host, {
        value: text, language: languageFor(path), theme: theme(), automaticLayout: true,
        minimap: { enabled: false }, scrollBeyondLastLine: false, fontSize: Math.round((window.__ralfFontPx || 14) * 0.95), tabSize: 4
      });
      var timer = null;
      editor.onDidChangeModelContent(function () {
        if (host.__silent) return;
        clearTimeout(timer);
        timer = setTimeout(function () { dotnet.invokeMethodAsync('OnEdited', editor.getValue()); }, 250);
      });
      editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, function () {
        clearTimeout(timer);
        dotnet.invokeMethodAsync('OnSave', editor.getValue());
      });
      host.__editor = editor;
    },
    // Replaces what the editor shows (a file was opened, reloaded or closed) without reporting it back as an edit.
    show: function (host, text, path) {
      var editor = host.__editor;
      if (!editor) return;
      host.__silent = true;
      try {
        editor.setValue(text);
        monaco.editor.setModelLanguage(editor.getModel(), languageFor(path));
        editor.setScrollPosition({ scrollTop: 0, scrollLeft: 0 });
      } finally { host.__silent = false; }
    },
    focus: function (host) { if (host.__editor) host.__editor.focus(); },
    dispose: function (host) {
      if (host && host.__editor) { host.__editor.dispose(); host.__editor = null; }
    }
  };
})();
