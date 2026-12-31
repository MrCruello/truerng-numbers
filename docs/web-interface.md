# Web interface

Use the app from a browser, through your own reverse proxy.

> **The app has no sign-in.** Anyone your proxy lets through can use the stick and see the results of what they
> generate. Your proxy must ask for a login and use HTTPS. Don't publish it without both.

The app only accepts connections from the PC it runs on (`127.0.0.1`), so the proxy must run on that PC too.
Other programs and users on that PC can also reach the port.

## Start it

Pick one:

- **Window:** in the **Device** tab, set the port and public address, then turn on **Web interface**. It runs
  while the window is open, and starts switched off next time.
- **Command line:** runs until you press Ctrl+C.

  ```
  truerng-cli serve --port 8080 --public-url https://rng.example.com
  ```

- **Windows service:** starts with Windows, with nobody signed in. Use an administrator prompt.

  ```
  truerng-cli service install --port 8080 --public-url https://rng.example.com
  truerng-cli service uninstall
  ```

`--public-url` is the address people type in the browser. Without it, only `http://localhost:8080` works.
Requests that name any other site are refused, so that a web page you visit can't use the port behind your back.
To use a folder, include it: `--public-url https://example.com/rng`.

`--port-name COM5` chooses a stick, and `--demo` uses simulated data.

## Caddy

Create the password hash with `caddy hash-password`. Caddy gets the HTTPS certificate itself.

```
rng.example.com {
    basic_auth {
        alice <hash>
    }
    reverse_proxy 127.0.0.1:8080 {
        header_up -Authorization
    }
}
```

In a folder, with `--public-url https://example.com/rng`:

```
example.com {
    redir /rng /rng/
    handle /rng/* {
        basic_auth {
            alice <hash>
        }
        reverse_proxy 127.0.0.1:8080 {
            header_up -Authorization
        }
    }
}
```

## nginx

```
server {
    listen 443 ssl;
    server_name rng.example.com;
    ssl_certificate     /path/to/fullchain.pem;
    ssl_certificate_key /path/to/privkey.pem;

    auth_basic "TrueRNG Numbers";
    auth_basic_user_file /path/to/htpasswd;
    client_max_body_size 6m;    # for your own word lists

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Authorization "";
        proxy_buffering off;    # keeps results out of nginx's temporary files
        proxy_request_buffering off;
    }
}
```

For a folder, use `location /rng/ {` with the same lines, and `--public-url https://example.com/rng`.

## Good to know

- **One program at a time can use the stick.** The service lets go of it 30 seconds after the last job, so the
  window can use it in between. If the stick is busy, the page says so.
- **One job runs at a time.** Others wait their turn. Anyone using the page can stop the running job.
- **White noise** is made on the PC first, then downloaded. You can close the page and come back to it in the same
  browser. The file is deleted once it has been sent, or an hour after it was made.
- **Other results** are kept in memory until the page has fetched them, for at most 10 minutes. They are never
  logged. The page makes up to 10,000 results at a time.
- **One-time pads** made here pass through your proxy, your connection and your browser's downloads folder. For
  messages that matter, make them on the PC with the stick.

## If something goes wrong

| What you see | What to do |
|---|---|
| "This address is not allowed" or "The request came from another site" | Set the public address to exactly what the browser shows, including `https://` and any port |
| The proxy says 502 or "bad gateway" | The app isn't running, or the port differs |
| The service doesn't start | Run the same options with `truerng-cli serve` to see the message |
