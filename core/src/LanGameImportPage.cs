namespace Arcadary.Core;

internal static class LanGameImportPage
{
    internal const string Html = """
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Add games · Arcadary</title>
        <style>
        body { margin: 0; background: #e7e7e7; color: #171717; font: 1rem/1.5 system-ui, sans-serif; }
        main { max-width: 32rem; margin: 10vh auto; padding: 1.5rem; }
        h1 { margin: 0 0 .75rem; font-size: 2rem; }
        label { display: block; margin-bottom: .35rem; }
        input, button { font: inherit; }
        input[type=text] { width: 9rem; padding: .55rem; border: 1px solid #777; background: #fff; }
        button { padding: .55rem 1rem; border: 1px solid #555; background: #d2d2d2; color: inherit; }
        :focus-visible { outline: 3px solid #276ee9; outline-offset: 2px; }
        #drop { border: 1px dashed #777; padding: 1.25rem; background: #eee; }
        #drop.active { outline: 3px solid #276ee9; }
        ul { padding-left: 1.25rem; overflow-wrap: anywhere; }
        </style>
        <main>
        <h1>Add games</h1>
        <form id="pair">
          <label for="code">Enter the 6-digit code on your launcher.</label>
          <input id="code" type="text" inputmode="numeric" autocomplete="off" autofocus required pattern="[0-9]{6}" maxlength="6">
          <button type="submit">Connect</button>
        </form>
        <section id="drop" hidden>
          <label for="files">Drop NES game files here or choose files.</label>
          <input id="files" type="file" accept=".nes" multiple>
        </section>
        <p id="status" role="status"></p>
        <ul id="results"></ul>
        </main>
        <script>
        const pair = document.querySelector('#pair');
        const code = document.querySelector('#code');
        const drop = document.querySelector('#drop');
        const files = document.querySelector('#files');
        const status = document.querySelector('#status');
        const results = document.querySelector('#results');
        let token;
        let queue = Promise.resolve();
        fetch('/pair/request', { method: 'POST' }).catch(() => {
          if (!token) status.textContent = 'Could not reach the launcher.';
        });
        pair.addEventListener('submit', async event => {
          event.preventDefault();
          const button = pair.querySelector('button');
          button.disabled = true;
          try {
            const response = await fetch('/pair', { method: 'POST', headers: { 'X-Pairing-Code': code.value } });
            const reply = await response.json();
            if (!response.ok) throw new Error(reply.error);
            token = reply.token;
            pair.hidden = true;
            drop.hidden = false;
            status.textContent = 'Connected';
            files.focus();
          } catch (error) {
            status.textContent = error instanceof TypeError ? 'Could not reach the launcher.' : error.message;
          } finally {
            button.disabled = false;
          }
        });
        async function upload(batch) {
          for (const file of batch) {
            status.textContent = 'Sending ' + file.name + '…';
            const row = results.appendChild(document.createElement('li'));
            try {
              const response = await fetch('/upload?name=' + encodeURIComponent(file.name), {
                method: 'POST', headers: { 'X-Upload-Token': token, 'Content-Type': 'application/octet-stream' }, body: file
              });
              const reply = await response.json();
              row.textContent = file.name + ' — ' + (response.ok ? reply.result : reply.error);
            } catch {
              row.textContent = file.name + ' — Could not send the file. Check the launcher and try again.';
            }
          }
          status.textContent = 'Finished';
        }
        function enqueue(fileList) {
          const batch = Array.from(fileList);
          queue = queue.then(() => upload(batch));
        }
        files.addEventListener('change', () => {
          enqueue(files.files);
          files.value = '';
        });
        drop.addEventListener('dragover', event => { event.preventDefault(); drop.classList.add('active'); });
        drop.addEventListener('dragleave', () => drop.classList.remove('active'));
        drop.addEventListener('drop', event => {
          event.preventDefault();
          drop.classList.remove('active');
          enqueue(event.dataTransfer.files);
        });
        </script>
        </html>
        """;
}
