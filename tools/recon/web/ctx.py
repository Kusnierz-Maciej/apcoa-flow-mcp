# ctx.py FILE LITERAL [before] [after] [max]  -- print context around each occurrence of LITERAL (for one-line
# minified JS such as main.dart.js, where grep prints megabytes). E.g. ctx.py main.dart.js '"priceOptions"' 600 300
import sys
t=open(sys.argv[1],encoding="utf-8").read(); pat=sys.argv[2]
b=int(sys.argv[3]) if len(sys.argv)>3 else 300; a=int(sys.argv[4]) if len(sys.argv)>4 else 300; mx=int(sys.argv[5]) if len(sys.argv)>5 else 10
i=0;n=0
while n<mx:
  i=t.find(pat,i)
  if i<0: break
  print(f"--- @{i}\n"+t[max(0,i-b):i+len(pat)+a].replace("\n","⏎")); i+=len(pat); n+=1
print("total:",t.count(pat))
