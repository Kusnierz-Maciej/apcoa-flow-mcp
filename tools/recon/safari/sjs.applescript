on run argv
	set code to read (POSIX file (item 1 of argv)) as «class utf8»
	tell application "Safari"
		repeat with w in windows
			repeat with t in tabs of w
				if (URL of t) contains "app.apcoaflow.com" then return (do JavaScript code in t)
			end repeat
		end repeat
	end tell
	error "no apcoaflow tab"
end run
