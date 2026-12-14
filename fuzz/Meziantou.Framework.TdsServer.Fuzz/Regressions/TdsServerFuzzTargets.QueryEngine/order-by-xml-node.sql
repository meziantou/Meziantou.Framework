SELECT n.Item.value('(@id)[1]', 'int') AS Item, Id
FROM xml_docs
CROSS APPLY Payload.nodes('/root/item') AS n(Item)
WHERE Id = 1
ORDER BY n.Item