# Owner locked out

Five wrong PINs in 10 minutes lock an account for 15 minutes. Anyone on the shop's network who keeps sending wrong
PINs for a user can keep that account locked. Another owner can still sign in; with one owner, use this.

You need to be at the main PC. No request over the network does this.

1. Open PowerShell with **Run as administrator** on the main PC.
2. Find the program: `(Get-CimInstance Win32_Service -Filter "Name='MadaraPOS'").PathName`
3. Run it with the user's sign-in name. The service may stay running:
   `& "<path to>\MadaraService.exe" --unlock owner`
4. Sign in straight away. A sign-in that is already open is not ended by later wrong PINs.

The unlock is written to the audit log with the Windows user who ran it.

## Then find who was sending the wrong PINs
In the audit log, `auth_login_fail` rows carry the sender's address in `new_json` (`from`), and `auth_suppressed`
rows say how many more refused requests came from an address. Take that device off the network. If it is one of the
shop's own computers, see who is using it. Change the owner's PIN if any of the wrong PINs may have been near it.
The sign-in screen warns after the third wrong PIN that 2 tries are left, then 1.
