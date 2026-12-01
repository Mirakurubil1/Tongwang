# ͬ����Tongwang��

ͬ����һ�� Windows ���������칤�ߣ�֧����������������Ϣ���ѡ�Ⱥ�ġ��ļ����䣬�Լ�ͬһ����ϵ���µĶ������˽�Ļ��⡣

һ̨�����ڿͻ���ѡ�񡸱�����Ϊ��������ͬһ�������ڵ���������ѡ���������������������������ľ����� IPv4 �Ͷ˿ڡ�Ĭ�϶˿�Ϊ `8765`��

## ��Դ�빹��

�� Windows 10 �� 11 x64 ��ʹ�� 64 λ CPython 3.13 ��ϵͳ�ṩ�� .NET Framework 4.x ������������Ŀ��Ŀ¼�����������

```powershell
python -m pip install Pillow
python windows/build.py --portable
```

���ɵ��ⰲװ���ļ��� `outputs/Tongwang-Portable-x64-v1.1.1.exe`��˫�����Դ�����ͻ��ˡ���Ϊ����ʱ��EXE ���ڵ�ǰ�û��»������������������Ҫ���ɴ�ͳ��װ�������� `python windows/build.py`��

- `windows/` ���� Windows �ͻ��ˡ���װ����͹����ű���
- `tongwang/` ��������������ˡ�SQLite �洢�߼�����������ݽ��档
- ���� `python -B verify_api.py` �ɼ��Ự�������� IP ��ʾ��������ͳ��װ������ PowerShell ������ `./windows/verify.ps1` �ɼ�鰲װ�����л������ͻ���Э�顣

���ڿ��ž�������ʹ�á��������������ݱ����� `%LOCALAPPDATA%\Tongwang\data`��
