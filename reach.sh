# 19 bytes back, the sixth d0 and the twelfth 02: a remote desktop server.
answer=$(timeout 8 bash -c '
  exec 3<>"/dev/tcp/$1/${2:-3389}" || exit 1
  printf "\x03\x00\x00\x13\x0e\xe0\x00\x00\x00\x00\x00\x01\x00\x08\x00\x03\x00\x00\x00" >&3
  head -c 19 <&3 | od -An -v -tx1 | tr -d " \n"' reach "$1" "$2" 2>&1)
code=$?
case "$answer" in
  03000013??d0??????????02*) echo 'REMOTE DESKTOP' ;;
  *) echo "no answer (code $code) ${answer:0:160}" ;;
esac
